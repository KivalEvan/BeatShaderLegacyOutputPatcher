using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.Unity.PreviewMonoShaderContract;
using Buffer = ShaderConversion.Unity.PreviewMonoShaderContract.Buffer;

namespace ShaderConversion.Unity
{
    // Recognized player storage; the caller checks source-shape eligibility. The pinned backend validates the mixed program/parameter
    // table and positional tier associations; this read-only view never writes a parameter entry.
    internal static partial class Preview2021PlayerProgramReader
    {
        internal sealed class Layout
        {
            internal int PassIndex;
            internal string LightMode, Fallback;
            internal int[] PassTypes, SubshaderPassCounts, Channels;
            internal Buffer[] Buffers;
            internal TextureInput[] Textures;
            internal string[] RequiredKeywords, DeferredRequirements, StateProperties;
            internal bool HasNonInstancedViewer, Original2021DiagnosticView;
            internal PreviewNativeSkinnedReadProof NativeSkinned176ReadProof;
            internal Preview2021VertexCameraProof VertexCamera;
        }

        internal sealed class FeatureFamily
        {
            internal int PassIndex;
            internal string[] Features;
            internal string[][] StageDomains;
            internal IReadOnlyDictionary<string, bool>[] States;
            internal IReadOnlyDictionary<string, bool> KeywordOverridability;
            internal string[] ReadLightingBlockers;
            internal bool VertexCamera;
        }

        internal sealed class BufferExtentConflict
        {
            internal readonly BufferExtentDeclaration[] Declarations;
            internal string BufferName { get; }

            internal BufferExtentConflict(string bufferName, IEnumerable<BufferExtentDeclaration> declarations)
            {
                BufferName = bufferName;
                Declarations = declarations.ToArray();
            }

            internal bool IsSeparatedAcross(IReadOnlyDictionary<string, bool>[] states, string[][] stageDomains)
            {
                foreach (var state in states)
                {
                    var selectedExtents = Declarations.Where(declaration =>
                    {
                        var domain = stageDomains[declaration.StageName == "progVertex" ? 0 : 1];
                        return state.All(feature => !domain.Contains(feature.Key, StringComparer.Ordinal)
                            || declaration.Keywords.Contains(feature.Key) == feature.Value);
                    })
                        .Select(declaration => Tuple.Create(declaration.Bytes, declaration.CommonBytes)).Distinct().ToArray();
                    if (selectedExtents.Length > 1) return false;
                }
                return true;
            }

            internal InvalidDataException ToInvalidDataException()
                => new InvalidDataException("Conflicting 2021 native/common buffer extents: " + BufferName);
        }

        internal sealed class BufferExtentDeclaration
        {
            internal int Bytes, CommonBytes, ShaderModel, Bucket;
            internal string StageName;
            internal string[] Keywords;
        }

        private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        internal sealed class Variant
        {
            internal AssetTypeValueField Record, Common;
            internal object Program, Parameters, OriginalProgram;
            internal Variant OriginalVariant;
            internal string[] Keywords;
            internal int Bucket, ProgramIndex, ParameterIndex;
            internal string StageName;
            internal Original2021SourceData OriginalSource;
        }

        internal static Layout Read(AssetTypeValueField tree, ShaderConversionReport report)
            => Read(tree, report, null, false, out _, out _, false);

        internal static FeatureFamily ReadFeatureFamily(AssetTypeValueField tree, ShaderConversionReport report)
        {
            Read(tree, report, null, true, out var family, out _, false); return family;
        }

        internal static Layout ReadSelected(AssetTypeValueField tree, ShaderConversionReport report, IReadOnlyDictionary<string, bool> states)
        {
            if (states == null) throw new ArgumentNullException(nameof(states));
            return Read(tree, report, states, false, out _, out _, false);
        }

        internal static bool TryReadUnionForFeatureRouting(AssetTypeValueField tree, ShaderConversionReport report,
            out Layout layout, out BufferExtentConflict conflict)
        {
            layout = Read(tree, report, null, false, out _, out conflict, true);
            return conflict == null;
        }

        // Cold source authentication is shared by every pass read in an explicit ordered family.
        // It grants no native input, renderer, camera or scheduling permission.
        internal sealed class AuthenticatedSource
        {
            internal readonly AssetTypeValueField Tree, Form;
            internal readonly ShaderConversionReport Report;
            internal readonly IReadOnlyList<AssetTypeValueField> Subshaders, Passes;
            internal readonly IDictionary Programs;
            internal readonly Variant[] Variants;
            internal readonly string[] KeywordNames;
            internal readonly byte[] KeywordFlags;
            internal readonly bool OriginalView;
            internal readonly Func<AssetTypeValueField, Variant[]> Records;
            internal readonly IReadOnlyList<Tuple<AssetTypeValueField, int, string>> Candidates;
            internal readonly IReadOnlyList<string> Deferred;

            internal AuthenticatedSource(AssetTypeValueField tree, ShaderConversionReport report, AssetTypeValueField form,
                IReadOnlyList<AssetTypeValueField> subshaders, IReadOnlyList<AssetTypeValueField> passes, IDictionary programs,
                Variant[] variants, string[] keywordNames, byte[] keywordFlags, bool originalView,
                Func<AssetTypeValueField, Variant[]> records, IReadOnlyList<Tuple<AssetTypeValueField, int, string>> candidates,
                IReadOnlyList<string> deferred)
            {
                Tree = tree; Report = report; Form = form; Subshaders = subshaders; Passes = passes; Programs = programs;
                Variants = variants; KeywordNames = keywordNames; KeywordFlags = keywordFlags; OriginalView = originalView;
                Records = records; Candidates = candidates; Deferred = deferred;
            }
        }

        // Metadata only. The private source clone retains the complete tree and report association;
        // buffers and feature cohorts remain separate for each original authored pass.
        internal sealed partial class OrderedCameraFamily
        {
            private readonly AuthenticatedSource source;
            internal ShaderConversionReport Report => source.Report;
            internal string SourceShaderSha256 { get; }
            internal IReadOnlyList<FeatureFamily> Passes { get; }
            internal bool RuntimeAdmissionAllowed => false;

            internal IReadOnlyList<CameraAuxiliaryPassOmission> Omissions { get; }
            internal OrderedCameraFamily(AuthenticatedSource source, FeatureFamily[] passes)
            {
                this.source = source;
                SourceShaderSha256 = PreviewCameraCaptureArtifact.Hash(source.Tree.WriteToByteArray(false));
                Passes = System.Array.AsReadOnly(passes);
                if (source.Passes.Count == passes.Length) return;
                var omitted = new CameraAuxiliaryPassOmission[source.Passes.Count - passes.Length];
                for (int index = passes.Length; index < source.Passes.Count; index++)
                {
                    var pass = source.Passes[index];
                    var mode = Items(Get(Get(pass, "m_State"), "m_Tags"), "tags")
                        .Single(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase));
                    var kind = index == 1 ? CameraAuxiliaryPassKind.AdditionalLights : CameraAuxiliaryPassKind.ShadowCasting;
                    omitted[index - passes.Length] = new CameraAuxiliaryPassOmission(Report, SourceShaderSha256, index, Get(mode, "second").AsString,
                        PreviewCameraCaptureArtifact.Hash(pass.WriteToByteArray(false)), kind, Get(mode, "first").AsString);
                }
                Omissions = System.Array.AsReadOnly(omitted);
            }

            internal void ValidateSource(AssetTypeValueField tree, ShaderConversionReport report)
            {
                if (tree == null || !ReferenceEquals(report, Report)
                    || PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(false)) != SourceShaderSha256)
                    throw new InvalidDataException("Ordered Original-2021 metadata belongs to another exact source tree or report.");
            }

            internal AssetTypeValueField CopySourceTree() => source.Tree.Clone();

            internal Layout ReadSelected(int passIndex, IReadOnlyDictionary<string, bool> states)
            {
                if (states == null) throw new ArgumentNullException(nameof(states));
                RequirePass(passIndex);
                return Read(source, states, false, out _, out _, false, passIndex);
            }

            internal bool TryReadUnionForFeatureRouting(int passIndex, out Layout layout, out BufferExtentConflict conflict)
            {
                RequirePass(passIndex);
                layout = Read(source, null, false, out _, out conflict, true, passIndex);
                return conflict == null;
            }

            private void RequirePass(int passIndex)
            {
                if (passIndex < 0 || passIndex >= Passes.Count) throw new ArgumentOutOfRangeException(nameof(passIndex));
            }
        }

        internal static OrderedCameraFamily ReadCompleteOrderedCameraFamily(AssetTypeValueField tree, ShaderConversionReport report)
        {
            if (tree == null || report == null) throw new ArgumentNullException();
            var source = Authenticate(tree.Clone(), report, null, true, false);
            Require(source.OriginalView && source.Subshaders.Count == 1
                && source.Passes.Count >= 1 && source.Passes.Count <= 8
                && (source.Candidates.Count == source.Passes.Count
                    || source.Candidates.Count == 1 && source.Passes.Count == PreparedMonoCameraAliasProof.PlayerForwardSourcePassCount(report))
                && source.Candidates.Select(candidate => candidate.Item2).SequenceEqual(Enumerable.Range(0, source.Candidates.Count)),
                "Ordered Original-2021 metadata requires the complete bounded sole-subshader camera-pass family with only recognized auxiliary passes.");
            foreach (var pass in source.Passes)
            {
                Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6,
                    "Ordered Original-2021 metadata requires ordinary vertex/fragment passes.");
                foreach (string stage in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                    if (source.Records(Get(pass, stage)).Length != 0)
                        throw new NotSupportedException("Controlled preview does not schedule " + stage + ".");
            }
            var families = Enumerable.Range(0, source.Candidates.Count).Select(pass =>
            {
                Read(source, null, true, out var family, out _, false, pass);
                return family;
            }).ToArray();
            return new OrderedCameraFamily(source, families);
        }

        private static Layout Read(AssetTypeValueField tree, ShaderConversionReport report,
            IReadOnlyDictionary<string, bool> featureStates, bool inspectFeatures, out FeatureFamily family,
            out BufferExtentConflict extentConflict, bool captureFeatureExtentConflict)
        {
            var source = Authenticate(tree, report, featureStates, inspectFeatures, captureFeatureExtentConflict);
            return Read(source, featureStates, inspectFeatures, out family, out extentConflict, captureFeatureExtentConflict);
        }

        private static AuthenticatedSource Authenticate(AssetTypeValueField tree, ShaderConversionReport report,
            IReadOnlyDictionary<string, bool> featureStates, bool inspectFeatures, bool captureFeatureExtentConflict)
        {
            Require(!report.RuntimeRequirements.Any(requirement => requirement.Kind == "UnadmittedOriginalSpiLayerParityRepair"
                || requirement.OriginalSpiSource?.LayerParityRepair != null),
                "Original SPI layer parity repair requires authenticated native layer capability, original draw and source bindings; the diagnostic reader has no provider.");
            Require(!report.RuntimeRequirements.Any(requirement => requirement.Kind == "UnadmittedOriginalPipelineSourceControl"
                || requirement.OriginalTessellationSource?.SourceControl != null),
                "Original pipeline source control requires authenticated native draw and stage execution; the diagnostic reader has no provider.");
            Require(!report.RuntimeRequirements.Any(requirement => requirement.Kind == "UnadmittedOriginalSpiNativeFreeVaryingPair"
                || requirement.OriginalSpiSource?.NativeFreeVaryingPair != null),
                "Original native-free varying pairs require authenticated paired IA inputs, source draw semantics and rasterizer delivery; the diagnostic reader has no provider.");
            Require(!report.RuntimeRequirements.Any(requirement => requirement.Kind == "UnadmittedOriginalSpiUniformClippedExit"
                || requirement.OriginalSpiSource?.UniformClippedExit != null),
                "Original uniformly clipped exits require authenticated native guard bits and rasterizer delivery; the diagnostic reader has no provider.");
            Require(!report.RuntimeRequirements.Any(requirement => requirement.Kind == "UnadmittedOriginalPairedStaticGeometrySource"
                || requirement.OriginalTessellationSource?.PairedStaticGeometryCorrection != null),
                "Original paired static geometry requires authenticated complete native stage and draw delivery; the diagnostic reader has no provider.");
            Require(!report.RuntimeRequirements.Any(requirement => requirement.Kind == "UnadmittedOriginalSpiConstantCarrier"
                || requirement.Kind == "UnadmittedOriginalBuiltinMultiview"
                || requirement.OriginalBuiltinMultiview != null
                || requirement.OriginalSpiSource?.ConstantCarrier != null
                || (requirement.InstanceStage?.Plan?.ConstantCarrierValue).HasValue
                || (requirement.OriginalInstanceSource?.InstanceStage?.ConstantCarrierValue).HasValue),
                "Original literal fragment carriers and builtin multiview require an authenticated complete native draw and source cohort; the diagnostic reader has no provider.");
            Require(!report.RuntimeRequirements.Any(requirement => requirement.Kind == "OriginalConstantBufferViews"
                || requirement.Original2021Source?.OriginalBufferViewReads.Count > 0
                || requirement.OriginalSpiSource?.OriginalBufferViewReads.Count > 0
                || requirement.OriginalSpiSource?.PairedMonoBufferViews.Count > 0),
                "Original constant-buffer views require exact native identity, origin, extent, bits and lifetime; the diagnostic reader has no provider.");
            var inspection = Invoke("Unity2021ShaderSchema", "Inspect", tree, false);
            var programs = (IDictionary)Member(inspection, "Programs");
            var parameters = (IDictionary)Member(inspection, "Parameters");
            Require(programs.Count == report.OutputProgramCount, "2021 report/program count mismatch.");
            var keywordNames = (string[])Member(inspection, "KeywordNames");
            var keywordFlags = (byte[])Member(inspection, "KeywordFlags");
            int marker = System.Array.IndexOf(keywordNames, SupportContract.Keyword);
            int stereo = System.Array.IndexOf(keywordNames, "STEREO_INSTANCING_ON");
            Require(marker >= 0 && keywordFlags[marker] == 1 && stereo >= 0 && keywordFlags[stereo] == 0,
                "2021 converted selectors must retain the local compatibility marker and global SPI keyword.");
            var variants = Sequence(Member(inspection, "Variants")).Select(v => new Variant
            {
                Record = (AssetTypeValueField)Member(v, "Record"), Common = (AssetTypeValueField)Member(v, "CommonParameters"),
                Program = programs[(int)Member(v, "ProgramIndex")], Parameters = parameters[(int)Member(v, "ParameterIndex")],
                Bucket = (int)Member(v, "Bucket"), ProgramIndex = (int)Member(v, "ProgramIndex"),
                ParameterIndex = (int)Member(v, "ParameterIndex"), StageName = (string)Member(v, "StageName")
            }).ToArray();
            foreach (var variant in variants) variant.Keywords = (string[])Member(variant.Program, "Keywords");
            Require(!report.RuntimeRequirements.Any(requirement => requirement.Unity2021PipelineSource != null),
                "Original player pipelines require exact native stage, topology, draw and source-input delivery; offline proof supplies no runtime permission");
            Require(!report.RuntimeRequirements.Any(requirement => requirement.Unity2021MonoSource != null),
                "Player MONO source-eye banks require an explicit native original-draw data and viewport provider; metadata qualification grants no runtime admission.");
            var originalRequirements = report.RuntimeRequirements.Where(r => r.Original2021Source != null).ToArray();
            var originalSources = originalRequirements.Select(r => r.Original2021Source).ToArray();
            bool originalView = originalSources.Length != 0;
            Require(!captureFeatureExtentConflict || originalView && featureStates == null && !inspectFeatures,
                "Feature extent outcomes require the complete report-bound Original-2021 union read.");
            if (originalView)
            {
                Require(originalSources.Length == variants.Count(Added), "Original 2021 descriptor/selector count mismatch.");
                AuthenticateOriginalOccurrences(tree, variants, originalRequirements, marker, ((IList)Member(inspection, "Entries")).Count);
                foreach (var variant in variants.Where(Added))
                {
                    var source = variant.OriginalVariant;
                    Require(new[] { "Header", "CodeHeader", "Bindings" }.All(section =>
                        ((byte[])Member(source.Program, section)).SequenceEqual((byte[])Member(variant.Program, section)))
                        && ((string[])Member(source.Program, "LocalKeywords")).SequenceEqual((string[])Member(variant.Program, "LocalKeywords")),
                        "Original player appended program changes its exact source envelope or bindings.");
                    variant.OriginalProgram = source.Program;
                    Require(variant.OriginalSource != null && variant.OriginalSource.OriginalParameterIndex == variant.ParameterIndex
                        && variant.OriginalSource.OriginalPlayerBucket == variant.Bucket && variant.OriginalSource.Plan.Stereo
                        && variant.OriginalSource.Plan.Stage == (variant.StageName == "progVertex" ? 1 : 0),
                        "Original 2021 record disagrees with its report-bound source descriptor.");
                    if (variant.OriginalSource.UnobservedInstanceCarrier)
                    {
                        Require(variant.StageName == "progVertex" && variant.OriginalSource.StaticFirstEye == null
                            && !variant.OriginalSource.AppendedVertexLayer,
                            "Original 2021 unobserved carrier requires its unchanged vertex source without a conflicting derivative proof.");
                        // Reproduce only after the actual pass's complete peer metadata and
                        // mutual source links have been checked below.
                        continue;
                    }
                    var proof = variant.OriginalSource.StaticFirstEye == null
                        ? D3D11Original2021Source.Convert((byte[])Member(source.Program, "Dxbc"), variant.OriginalSource.Plan)
                        : ReproduceStaticFirstEye(tree, variants, source, variant.OriginalSource.StaticFirstEye);
                    Require(proof.RejectionKind == ProgramRejectionKind.None && proof.Program.SequenceEqual((byte[])Member(variant.Program, "Dxbc")),
                        "Original 2021 appended bytecode differs from its exact metadata-bound source proof.");
                }
            }
            Require(variants.Count(Added) == report.OutputProgramCount - report.OriginalProgramCount,
                "2021 appended selector count disagrees with the converted report.");
            var byRecord = variants.ToDictionary(v => v.Record);
            Variant[] Records(AssetTypeValueField stage)
            {
                Require(Items(stage, "m_SubPrograms").Count == 0, "2021 editor subprograms are outside the player reader.");
                return Items(stage, "m_PlayerSubPrograms").SelectMany(b => Items(b, "Array"))
                    .Select(r => byRecord.TryGetValue(r, out var variant) ? variant
                        : throw new InvalidDataException("2021 player record lacks its exact validated parameter association.")).ToArray();
            }

            var form = Get(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            Require(subs.Count > 0 && subs.Count <= 64, "Invalid authored subshader count.");
            var passes = Items(subs[0], "m_Passes");
            Require(passes.Count > 0 && passes.Count <= 64, "Invalid preview pass count.");
            if (originalView || inspectFeatures || featureStates != null)
            {
                if (inspectFeatures || featureStates != null)
                    Require(originalView, "Player feature selection requires complete original-2021 source descriptors.");
                // Validate every preserved added occurrence before selecting any scheduled layout.
                foreach (var sub in subs)
                foreach (var pass in Items(sub, "m_Passes"))
                {
                    var passNames = Items(pass, "m_NameIndices").ToDictionary(p => (long)Number(p, "second"), p => Get(p, "first").AsString);
                    var vertexRecords = Records(Get(pass, "progVertex"));
                    var pixelRecords = Records(Get(pass, "progFragment"));
                    var passVertices = vertexRecords.Where(Added).ToArray();
                    var passPixels = pixelRecords.Where(Added).ToArray();
                    foreach (var variant in passVertices.Concat(passPixels))
                    {
                        ValidateOriginalSourceMetadata(variant, passNames);
                        ReadTextureDeclarations(variant, passNames);
                    }
                    ValidateCompleteLinks(passVertices, passPixels);
                    ValidateUnobservedCarrierPrograms(vertexRecords, pixelRecords);
                }
            }
            var deferred = new List<string>();
            for (int i = 1; i < subs.Count; i++) deferred.Add("Authored subshader " + i + " retained without viewer scheduling; only the active primary subshader is supported.");
            var candidates = new List<Tuple<AssetTypeValueField, int, string>>();
            for (int i = 0; i < passes.Count; i++)
            {
                var pass = passes[i]; int type = Number(pass, "m_Type");
                if (type != 0) { deferred.Add("Capture/UsePass entry retained without scheduling (type " + type + ")."); continue; }
                string mode = Items(Get(Get(pass, "m_State"), "m_Tags"), "tags")
                    .Where(t => Get(t, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                    .Select(t => Get(t, "second").AsString).SingleOrDefault() ?? "";
                if (Records(Get(pass, "progVertex")).Any(Added) && Records(Get(pass, "progFragment")).Any(Added)
                    && (mode.Length == 0 || mode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase) || mode.Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase)
                        || originalView && passes.Count == 1 && mode.Equals("Vertex", StringComparison.OrdinalIgnoreCase)))
                    candidates.Add(Tuple.Create(pass, i, mode));
                else deferred.Add("Executable pass " + i + " (" + mode + ") retained without viewer scheduling.");
            }
            return new AuthenticatedSource(tree, report, form, subs, passes, programs, variants, keywordNames, keywordFlags,
                originalView, Records, candidates, deferred);
        }

        private static Layout Read(AuthenticatedSource snapshot,
            IReadOnlyDictionary<string, bool> featureStates, bool inspectFeatures, out FeatureFamily family,
            out BufferExtentConflict extentConflict, bool captureFeatureExtentConflict, int? selectedPass = null)
        {
            family = null;
            extentConflict = null;
            var tree = snapshot.Tree; var report = snapshot.Report; var form = snapshot.Form;
            var subs = snapshot.Subshaders; var passes = snapshot.Passes; var programs = snapshot.Programs; var variants = snapshot.Variants;
            var keywordNames = snapshot.KeywordNames; var keywordFlags = snapshot.KeywordFlags; bool originalView = snapshot.OriginalView;
            var Records = snapshot.Records; var candidates = snapshot.Candidates; var deferred = new List<string>(snapshot.Deferred);
            if (candidates.Count == 0) throw new NotSupportedException("Controlled preview has no admissible converted camera pass. Stored primary pass roles: "
                + string.Join(", ", passes.Select((pass, index) => index + ":" + (Items(Get(Get(pass, "m_State"), "m_Tags"), "tags")
                    .Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                    .Select(tag => Get(tag, "second").AsString).SingleOrDefault() ?? "Always"))) + ".");
            if (!selectedPass.HasValue && candidates.Count != 1) throw new NotSupportedException("Controlled preview requires exactly one converted viewer pass; authored multipass scheduling remains unsupported (candidates " + candidates.Count + ").");
            var selected = selectedPass.HasValue ? candidates.Single(candidate => candidate.Item2 == selectedPass.Value) : candidates[0];
            var selectedVertices = Records(Get(selected.Item1, "progVertex")).Where(Added).ToArray();
            var selectedPixels = Records(Get(selected.Item1, "progFragment")).Where(Added).ToArray();
            var names = Items(selected.Item1, "m_NameIndices").ToDictionary(p => (long)Number(p, "second"), p => Get(p, "first").AsString);
            var properties = Items(Get(form, "m_PropInfo"), "m_Props").ToDictionary(p => Get(p, "m_Name").AsString, StringComparer.Ordinal);
            bool vertexCamera = selected.Item3.Equals("Vertex", StringComparison.OrdinalIgnoreCase);
            if (vertexCamera) ValidateVertexCameraPrograms(selectedVertices, selectedPixels, names, properties.Keys);
            if (inspectFeatures || featureStates != null)
            {
                foreach (var pixel in selectedPixels)
                foreach (var texture in ReadTextureDeclarations(pixel, names).Where(texture => texture.Name == "_CameraDepthTexture"))
                {
                    Require(texture.Dimension == 5 && !properties.ContainsKey(texture.Name),
                        "An authored or non-array camera-depth input requires its original producer.");
                    ReadCameraArrayDepth(pixel, texture, selectedVertices, selectedPixels, names, programs);
                }
                var selectedFamily = ReadFeatureCohorts(selected.Item2, selectedVertices, selectedPixels, keywordNames, keywordFlags);
                selectedFamily.VertexCamera = vertexCamera;
                family = selectedFamily;
                if (inspectFeatures) return null;
                Require(new HashSet<string>(selectedFamily.Features, StringComparer.Ordinal).SetEquals(featureStates.Keys),
                    "Original-2021 feature selection differs from its complete stored keyword domain.");
                if (featureStates.Any(state => state.Value && Instanced(state.Key)))
                    throw new NotSupportedException("Original-2021 feature selection has no original object-instancing provider; re-register with a supported native selector state.");
                Require(selectedFamily.States.Any(state => selectedFamily.Features.All(feature => state[feature] == featureStates[feature])),
                    "Original-2021 native feature state has no complete stored non-instanced vertex/fragment pair.");
                var vertices = SelectFeatures(selectedVertices, featureStates);
                var pixels = SelectFeatures(selectedPixels, featureStates);
                ValidateSelectedLinks(vertices, pixels, selectedPass.HasValue ? selectedVertices : null,
                    selectedPass.HasValue ? selectedPixels : null);
            }
            var buffers = new Dictionary<string, Buffer>(StringComparer.Ordinal);
            var bufferDeclarations = captureFeatureExtentConflict
                ? new Dictionary<string, List<BufferExtentDeclaration>>(StringComparer.Ordinal) : null;
            var textures = new Dictionary<string, TextureInput>(StringComparer.Ordinal);
            var channels = new HashSet<int>();
            HashSet<string> requiredKeywords = null; bool nonInstanced = true;
            foreach (string stageName in new[] { "progVertex", "progFragment" })
            {
                var records = Records(Get(selected.Item1, stageName)).Where(Added).ToArray();
                if (featureStates != null) records = SelectFeatures(records, featureStates);
                if (records.Length == 0 || records.Length > 2048)
                    throw new InvalidDataException(AddedStageSelectionFailure(report, selected.Item2, stageName, records.Length, featureStates));
                nonInstanced &= records.Any(r => !r.Keywords.Any(Instanced));
                foreach (var variant in records)
                {
                    if (variant.Bucket != 3) throw new NotSupportedException("Controlled 2021 preview requires compiler-collapsed tier-independent player records.");
                    ProgramShaderModel(variant);
                    var selectors = new HashSet<string>(variant.Keywords, StringComparer.Ordinal);
                    if (requiredKeywords == null) requiredKeywords = new HashSet<string>(selectors, StringComparer.Ordinal);
                    else requiredKeywords.IntersectWith(selectors);
                    foreach (var buffer in variant.OriginalSource == null ? ReadBuffers(variant, names, report) : ReadOriginalBuffers(variant, names))
                    {
                        buffer.RequiredKeywords = new HashSet<string>(selectors, StringComparer.Ordinal);
                        if (captureFeatureExtentConflict)
                        {
                            if (!bufferDeclarations.TryGetValue(buffer.Name, out var declarations))
                                bufferDeclarations.Add(buffer.Name, declarations = new List<BufferExtentDeclaration>());
                            var currentDeclaration = new BufferExtentDeclaration
                            {
                                Bytes = buffer.Bytes, CommonBytes = buffer.CommonBytes,
                                StageName = stageName, ShaderModel = ProgramShaderModel(variant),
                                Bucket = variant.Bucket, Keywords = variant.Keywords
                            };
                            bool hasExtentConflict = declarations.Any(declaration => declaration.Bytes != currentDeclaration.Bytes
                                || declaration.CommonBytes != 0 && currentDeclaration.CommonBytes != 0
                                    && declaration.CommonBytes != currentDeclaration.CommonBytes);
                            if (hasExtentConflict && buffer.Name == "$Globals")
                            {
                                extentConflict = new BufferExtentConflict(buffer.Name, declarations.Concat(new[] { currentDeclaration }));
                                return null;
                            }
                            declarations.Add(currentDeclaration);
                        }
                        if (!buffers.TryGetValue(buffer.Name, out var existing)) buffers.Add(buffer.Name, buffer);
                        else
                        {
                            if (existing.Bytes != buffer.Bytes || existing.CommonBytes != buffer.CommonBytes
                                && existing.CommonBytes != 0 && buffer.CommonBytes != 0)
                                throw new InvalidDataException("Conflicting 2021 native/common buffer extents: " + buffer.Name);
                            Require(existing.DeferredOriginalInstancing == buffer.DeferredOriginalInstancing, "Conflicting original 2021 instance ownership: " + buffer.Name);
                            existing.CommonBytes = Math.Max(existing.CommonBytes, buffer.CommonBytes);
                            existing.RequiredKeywords.IntersectWith(selectors);
                            existing.Fields = existing.Fields.Concat(buffer.Fields).GroupBy(f => f.Name, StringComparer.Ordinal).Select(g =>
                            { Require(g.All(f => f.Key == g.First().Key), "Conflicting native field layouts: " + buffer.Name + "/" + g.Key); return g.First(); }).ToArray();
                        }
                    }
                    foreach (var texture in ReadTextureDeclarations(variant, names))
                    {
                        string name = texture.Name; int dimension = texture.Dimension;
                        properties.TryGetValue(name, out var property);
                        int propertyType = property == null ? -1 : Number(property, "m_Type");
                        var defaultTexture = propertyType == 4 ? Get(property, "m_DefTexture") : null;
                        CameraDepthArraySourceLayout currentDepth = null;
                        if (originalView && name == "_CameraDepthTexture")
                        {
                            Require(dimension == 5 && property == null,
                                "An authored or non-array camera-depth input requires its original producer.");
                            currentDepth = ReadCameraArrayDepth(variant, texture, selectedVertices, selectedPixels, names, programs);
                        }
                        if (originalView && currentDepth == null && !(vertexCamera && name == PreviewMonoShaderContract.BloomTextureName && dimension == 2 && property == null)
                            && (defaultTexture == null || Number(defaultTexture, "m_TexDim") != dimension))
                            throw new NotSupportedException("Original 2021 diagnostic preview requires an exact authored material texture; no native/capture/packed resource provider is supplied for "
                                + name + " (serialized dimension " + dimension + ").");
                        if (textures.TryGetValue(name, out var existing))
                        {
                            Require(existing.Dimension == dimension && (existing.CurrentCameraArrayDepth != null) == (currentDepth != null),
                                "Conflicting texture dimension/provider: " + name);
                            existing.RequiredKeywords.IntersectWith(selectors);
                        }
                        else textures.Add(name, new TextureInput
                        {
                            Name = name, Dimension = dimension, RequiredKeywords = new HashSet<string>(selectors, StringComparer.Ordinal),
                            SerializedPropertyType = propertyType, SerializedDefaultDimension = defaultTexture == null ? 0 : Number(defaultTexture, "m_TexDim"),
                            SerializedDefaultName = defaultTexture == null ? null : Get(defaultTexture, "m_DefaultName").AsString,
                            CurrentCameraArrayDepth = currentDepth
                        });
                    }
                    if (stageName == "progVertex")
                    {
                        // UnityProgram.Parse has already proved the exact 8 + count*8 channel envelope.
                        var channelBytes = (byte[])Member(variant.Program, "Bindings"); int count = BitConverter.ToInt32(channelBytes, 4);
                        for (int i = 0; i < count; i++)
                        {
                            int source = BitConverter.ToInt32(channelBytes, 8 + i * 8);
                            Require(source >= 0 && source < 32, "Invalid 2021 native vertex channel source.");
                            channels.Add(source);
                        }
                    }
                }
            }
            foreach (string stage in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                if (Records(Get(selected.Item1, stage)).Length != 0) throw new NotSupportedException("Controlled preview does not schedule " + stage + ".");
            if (originalView)
            {
                Require(nonInstanced && buffers.TryGetValue("UnityStereoGlobals", out var view) && view.Bytes == 1088
                    && view.Fields.Any(f => f.Name == "unity_StereoMatrixVP") && view.Fields.All(SupportedOriginalViewField),
                    "Original 2021 diagnostic preview requires its measured camera-only stereo layout and a non-instanced selector in both stages.");
                foreach (var buffer in buffers.Values.Where(b => b.DeferredOriginalInstancing))
                    Require(buffer.RequiredKeywords.Contains("INSTANCING_ON"), "Original 2021 instance bank is required by a non-instanced selector: " + buffer.Name);
                deferred.Add("Diagnostic original-2021 current camera/material inputs retain native source addresses; all original complete buffer bits, source producers and dispatch obligations remain unfulfilled. Original object-instanced execution is unsupported.");
            }
            else if (!buffers.ContainsKey("UnityStereoViewBuffer")) throw new NotSupportedException("The selected 2021 pass has no converted paired-eye UnityStereoViewBuffer; retained original stereo/native producers remain unavailable.");
            deferred.AddRange(report.RuntimeRequirements.Select(r => r.Kind + ": " + r.BindingName));
            string fallback = Get(form, "m_FallbackName").AsString ?? "";
            if (fallback.Length != 0) deferred.Add("Authored fallback '" + fallback + "' retained; appended native fallback subshaders are not scheduled.");
            return new Layout
            {
                PassIndex = selected.Item2, LightMode = selected.Item3, Fallback = fallback,
                PassTypes = passes.Select(p => Number(p, "m_Type")).ToArray(), SubshaderPassCounts = subs.Select(s => Items(s, "m_Passes").Count).ToArray(),
                Buffers = buffers.Values.ToArray(), Textures = textures.Values.ToArray(), Channels = channels.OrderBy(c => c).ToArray(),
                RequiredKeywords = requiredKeywords.Where(k => k != SupportContract.Keyword && k != "STEREO_INSTANCING_ON").OrderBy(k => k, StringComparer.Ordinal).ToArray(),
                HasNonInstancedViewer = nonInstanced, Original2021DiagnosticView = originalView, DeferredRequirements = deferred.Distinct(StringComparer.Ordinal).ToArray(),
                NativeSkinned176ReadProof = featureStates == null && buffers.TryGetValue("UnityPerDraw", out var nativeDraw)
                    ? originalView
                        ? ReadOriginalNativeSkinned176(report, selected.Item2, nativeDraw, selectedVertices.Concat(selectedPixels).ToArray(), variants, names)
                        : ReadNativeSkinned176(report, selected.Item2, nativeDraw, selectedVertices.Concat(selectedPixels).ToArray(), variants, names)
                    : null,
                VertexCamera = vertexCamera ? CreateVertexCameraProof(report, selected.Item2, buffers.Values.ToArray(), textures.Values.ToArray(),
                    selectedVertices.Concat(selectedPixels).Where(variant => featureStates == null || SelectFeatures(new[] { variant }, featureStates).Length != 0).ToArray(), names) : null,
                StateProperties = passes.Where(p => Number(p, "m_Type") == 0).SelectMany(p => NamedStateProperties(Get(p, "m_State"))).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToArray()
            };
        }

        private static PreviewNativeSkinnedReadProof ReadOriginalNativeSkinned176(ShaderConversionReport report, int pass,
            Buffer draw, Variant[] selected, Variant[] variants, Dictionary<long, string> names)
        {
            if (report.OutputProgramCount != report.OriginalProgramCount + 2 || selected.Length != 2
                || selected.Count(variant => variant.StageName == "progVertex") != 1
                || selected.Count(variant => variant.StageName == "progFragment") != 1
                || selected.Any(variant => variant.OriginalSource == null || variant.Keywords.Any(Instanced)
                    || variant.OriginalSource.StaticFirstEye != null || variant.OriginalSource.Plan.BaseBuffer.HasValue
                    || variant.OriginalSource.Plan.StructuredBufferRegister.HasValue)
                || !PreviewNativePerDrawPrefix.Matches(draw, 176, PreviewNativePerDrawPrefix.Fields.ObjectToWorld,
                    PreviewNativePerDrawPrefix.Fields.WorldToObject | PreviewNativePerDrawPrefix.Fields.WorldTransformParams)) return null;
            var allowed = new int[11]; var observed = new int[11]; var identities = new List<string>();
            foreach (var field in draw.Fields)
                for (int row = field.Offset / 16; row < field.Offset / 16 + (field.Rows == 4 ? 4 : 1); row++) allowed[row] = 15;
            foreach (var variant in selected)
            {
                var sources = variants.Where(source => !Added(source) && source.StageName == variant.StageName
                    && source.Bucket == variant.Bucket && source.ParameterIndex == variant.ParameterIndex
                    && source.Keywords.SequenceEqual(variant.Keywords.Where(keyword => keyword != SupportContract.Keyword))).ToArray();
                if (sources.Length != 1 || sources[0].ProgramIndex != variant.OriginalSource.OriginalProgramIndex
                    || !ReferenceEquals(sources[0].Program, variant.OriginalProgram)
                    || !sources[0].Common.WriteToByteArray(false).SequenceEqual(variant.Common.WriteToByteArray(false))
                    || !((byte[])Member(sources[0].Program, "Bindings")).SequenceEqual((byte[])Member(variant.Program, "Bindings"))) return null;
                // Revalidate both stored parameter sources against the complete report before
                // proving only this native prefix. Other original buffer/dispatch obligations remain deferred.
                var groups = ReadOriginalBuffers(variant, names).ToArray();
                var metadata = variant.OriginalSource.Buffers;
                var native = groups.SingleOrDefault(group => group.Name == "UnityPerDraw");
                var nativeMetadata = metadata.SingleOrDefault(group => group.BindingName == "UnityPerDraw");
                if (native != null && (native.Bytes != draw.Bytes || native.CommonBytes != draw.Bytes
                    || nativeMetadata.Fields.Any(field => !field.Common)
                    || !native.Fields.OrderBy(field => field.Name, StringComparer.Ordinal).Select(field => field.Key)
                        .SequenceEqual(draw.Fields.OrderBy(field => field.Name, StringComparer.Ordinal).Select(field => field.Key)))) return null;
                if (variant.StageName == "progVertex" && native == null) return null;
                var known = metadata.ToDictionary(group => group.Register, group => group.VariantByteSize / 16);
                foreach (var program in new[] { sources[0], variant })
                    if (!PreviewUnconsumedVaryingProof.NativeSkinnedProgramReads((byte[])Member(program.Program, "Dxbc"),
                        native == null ? -1 : nativeMetadata.Register, allowed, observed, known)) return null;
                identities.Add(variant.StageName + ":" + variant.ProgramIndex + ":" + PreviewCameraCaptureArtifact.Hash((byte[])Member(variant.Program, "Dxbc"))
                    + ":source=" + sources[0].ProgramIndex + ":" + PreviewCameraCaptureArtifact.Hash((byte[])Member(sources[0].Program, "Dxbc"))
                    + ":record=" + PreviewCameraCaptureArtifact.Hash(variant.Record.WriteToByteArray(false)));
            }
            return new PreviewNativeSkinnedReadProof(report, pass, draw, identities, observed);
        }

        private static PreviewNativeSkinnedReadProof ReadNativeSkinned176(ShaderConversionReport report, int pass,
            Buffer draw, Variant[] selected, Variant[] variants, Dictionary<long, string> names)
        {
            // This SPI-only player append retains common object matrices. Inspect both
            // preserved and added programs before delegating those matrices to DrawRenderer.
            if (!report.RuntimeRequirements.Any(requirement => requirement.Kind == "Unity2021OriginalSpiNativeBinding")
                || report.OutputProgramCount != report.OriginalProgramCount + 2 || selected.Length != 2
                || !PreviewNativePerDrawPrefix.Matches(draw, 176, PreviewNativePerDrawPrefix.Fields.ObjectToWorld,
                    PreviewNativePerDrawPrefix.Fields.WorldToObject | PreviewNativePerDrawPrefix.Fields.WorldTransformParams)) return null;
            var allowed = new int[11]; var observed = new int[11]; var identities = new List<string>();
            foreach (var field in draw.Fields)
                for (int row = field.Offset / 16; row < field.Offset / 16 + (field.Rows == 4 ? 4 : 1); row++) allowed[row] = 15;
            foreach (var variant in selected)
            {
                var sources = variants.Where(source => !Added(source) && source.StageName == variant.StageName
                    && source.Bucket == variant.Bucket
                    && source.Keywords.SequenceEqual(variant.Keywords.Where(keyword => keyword != SupportContract.Keyword))).ToArray();
                if (sources.Length != 1) return null;
                var source = sources[0];
                if (!((byte[])Member(source.Program, "Bindings")).SequenceEqual((byte[])Member(variant.Program, "Bindings"))) return null;
                foreach (var program in new[] { source, variant })
                {
                    var groups = ReadBuffers(program, names, report).ToArray();
                    var native = groups.SingleOrDefault(group => group.Name == "UnityPerDraw");
                    if (native != null && (native.Bytes != draw.Bytes || !native.Fields.OrderBy(field => field.Name, StringComparer.Ordinal)
                        .Select(field => field.Key).SequenceEqual(draw.Fields.OrderBy(field => field.Name, StringComparer.Ordinal).Select(field => field.Key)))) return null;
                    var slots = Items(program.Common, "m_ConstantBufferBindings")
                        .ToDictionary(binding => Name(binding, names), binding => Number(binding, "m_Index"), StringComparer.Ordinal);
                    foreach (var binding in Sequence(Member(program.Parameters, "Bindings")).Where(binding => (int)Member(binding, "Kind") == 1))
                        slots.Add((string)Member(binding, "Name"), (int)Member(binding, "Slot"));
                    var known = groups.ToDictionary(group => slots[group.Name], group => group.Bytes / 16);
                    if (!PreviewUnconsumedVaryingProof.NativeSkinnedProgramReads((byte[])Member(program.Program, "Dxbc"),
                        native == null ? -1 : slots["UnityPerDraw"], allowed, observed, known)) return null;
                }
                identities.Add(variant.StageName + ":" + variant.ProgramIndex + ":" + PreviewCameraCaptureArtifact.Hash((byte[])Member(variant.Program, "Dxbc"))
                    + ":source=" + source.ProgramIndex + ":" + PreviewCameraCaptureArtifact.Hash((byte[])Member(source.Program, "Dxbc"))
                    + ":record=" + PreviewCameraCaptureArtifact.Hash(variant.Record.WriteToByteArray(false)));
            }
            return new PreviewNativeSkinnedReadProof(report, pass, draw, identities, observed);
        }

        private static int ProgramShaderModel(Variant variant)
        {
            uint programType = Convert.ToUInt32(Member(variant.Program, "ProgramType"));
            int stage = variant.StageName == "progVertex" ? 1 : variant.StageName == "progFragment" ? 0 : -1;
            if (stage < 0) throw new NotSupportedException("Only converted vertex and fragment preview stages are supported.");

            if (variant.OriginalSource == null)
            {
                uint expected = stage == 1 ? 15u : 17u;
                Require(programType == expected, "Converted non-original player stages require the existing SM4 vertex/fragment profile.");
                return 4;
            }

            Require(variant.OriginalSource.Plan.Stage == stage, "Original source report stage differs from its serialized player stage.");
            if (stage == 1)
            {
                Require(programType == 15u || programType == 16u,
                    "Original source vertex program is outside the validated SM4/SM5 model set.");
                return programType == 15u ? 4 : 5;
            }

            Require(programType == 17u || programType == 18u,
                "Original source fragment program is outside the validated SM4/SM5 model set.");
            return programType == 17u ? 4 : 5;
        }

        private sealed class TextureDeclaration
        {
            internal string Name;
            internal int Dimension, Register, Sampler;
        }

        private static CameraDepthArraySourceLayout ReadCameraArrayDepth(Variant pixel, TextureDeclaration texture,
            Variant[] vertices, Variant[] pixels, Dictionary<long, string> names, IDictionary programs)
        {
            Require(pixel.StageName == "progFragment" && pixel.OriginalSource != null && pixel.OriginalSource.Plan.Stereo
                && !pixel.Keywords.Contains("INSTANCING_ON") && pixel.Bucket == 3,
                "Current camera array depth requires a non-object-instanced original SPI pixel selector.");
            var shared = new HashSet<string>(vertices.SelectMany(variant => variant.Keywords), StringComparer.Ordinal);
            shared.IntersectWith(pixels.SelectMany(variant => variant.Keywords));
            string Features(Variant variant) => string.Join("|", variant.Keywords.Where(shared.Contains).OrderBy(key => key, StringComparer.Ordinal));
            var linked = vertices.Where(vertex => vertex.Bucket == pixel.Bucket && Features(vertex) == Features(pixel)).ToArray();
            Require(linked.Length > 0 && linked.All(vertex => vertex.OriginalSource != null && !vertex.Keywords.Contains("INSTANCING_ON")
                    && vertex.OriginalSource.LinkedOriginalProgramIndices.Contains(pixel.OriginalSource.OriginalProgramIndex))
                && pixel.OriginalSource.LinkedOriginalProgramIndices.OrderBy(index => index).SequenceEqual(
                    linked.Select(vertex => vertex.OriginalSource.OriginalProgramIndex).Distinct().OrderBy(index => index)),
                "Current camera array depth lacks its complete independently selected VS/PS association.");
            CameraDepthArraySourceLayout result = null;
            foreach (var vertex in linked)
            {
                ReadOriginalBuffers(vertex, names).ToArray(); // Recheck the exact composed metadata, not only report fields.
                Original2021SourceBuffer Group(Original2021SourceData source, string name)
                {
                    var groups = source.Buffers.Where(buffer => buffer.BindingName == name).ToArray();
                    Require(groups.Length == 1, "Current camera array depth lacks an exact " + name + " group."); return groups[0];
                }
                Original2021SourceField Field(Original2021SourceBuffer group, string name, int rows, int columns, int count)
                {
                    var fields = group.Fields.Where(field => field.BindingName == name).ToArray();
                    Require(fields.Length == 1 && fields[0].UnityNumericType == 0 && fields[0].Rows == rows && fields[0].Columns == columns
                        && fields[0].ArrayElements == count && fields[0].ByteOffset % 16 == 0 && fields[0].StructureName == null,
                        "Current camera array depth has an unqualified typed field: " + name); return fields[0];
                }
                var stereo = Group(vertex.OriginalSource, "UnityStereoGlobals");
                var view = Field(stereo, "unity_StereoMatrixV", 4, 4, 2);
                var vp = Field(stereo, "unity_StereoMatrixVP", 4, 4, 2);
                var camera = Group(vertex.OriginalSource, "UnityPerCamera"); var sign = Field(camera, "_ProjectionParams", 1, 4, 0);
                var pixelCamera = Group(pixel.OriginalSource, "UnityPerCamera"); var z = Field(pixelCamera, "_ZBufferParams", 1, 4, 0);
                var layout = new CameraDepthArraySourceLayout(texture.Register, texture.Sampler, stereo.Register,
                    view.ByteOffset / 16, vp.ByteOffset / 16, new BufferScalarLocation(camera.Register, sign.ByteOffset / 16, 0), pixelCamera.Register, z.ByteOffset / 16);
                // Appended vertices already preserve every source instruction and the same physical parity layer.
                // The pixel stage is reproduced above; this independent dataflow proof checks its original resource use.
                var proof = D3D11CameraDepthArrayContract.Validate((byte[])Member(programs[vertex.OriginalSource.OriginalProgramIndex], "Dxbc"),
                    (byte[])Member(programs[pixel.OriginalSource.OriginalProgramIndex], "Dxbc"),
                    vertex.OriginalSource.Plan, pixel.OriginalSource.Plan, layout);
                Require(proof.Success, "Current camera array depth source addressing: " + string.Join("; ", proof.Diagnostics));
                result = layout;
            }
            return result;
        }

        private static TextureDeclaration[] ReadTextureDeclarations(Variant variant, Dictionary<long, string> names)
        {
            var declarations = new List<TextureDeclaration>();
            void Add(string name, int dimension, int register, int sampler, bool multisampled)
            {
                Require(!multisampled && (dimension == 2 || dimension == 3 || dimension == 4 || dimension == 5)
                    && name.Length != 0 && register >= 0 && register < 128 && sampler >= -1 && sampler < 16,
                    "Invalid or unsupported original 2021 texture declaration.");
                Require(!declarations.Any(texture => texture.Name == name || texture.Register == register),
                    "Ambiguous common/variant original 2021 texture identity or resource slot.");
                declarations.Add(new TextureDeclaration { Name = name, Dimension = dimension, Register = register, Sampler = sampler });
            }
            foreach (var texture in Items(variant.Common, "m_TextureParams"))
                Add(Name(texture, names), Number(texture, "m_Dim"), Number(texture, "m_Index"), Number(texture, "m_SamplerIndex"),
                    Get(texture, "m_MultiSampled").AsBool);
            foreach (var binding in Sequence(Member(variant.Parameters, "Bindings")))
            {
                if (Convert.ToInt32(Member(binding, "Kind")) != 0) continue;
                int flags = Convert.ToInt32(Member(binding, "TextureFlags"));
                Add((string)Member(binding, "Name"), flags >> 1, Convert.ToInt32(Member(binding, "Slot")),
                    Convert.ToInt32(Member(binding, "Extra")), (flags & 1) != 0);
            }
            if (variant.OriginalSource != null)
                Require(declarations.Count == variant.OriginalSource.Textures.Count && declarations.Zip(variant.OriginalSource.Textures,
                    (actual, source) => actual.Name == source.BindingName && actual.Dimension == source.UnityDimension
                        && actual.Register == source.Register && actual.Sampler == source.SamplerRegister).All(same => same),
                    "Original 2021 texture declarations differ from the exact metadata/DXBC-proved source descriptor.");
            return declarations.ToArray();
        }

        private static StageConversionResult ReproduceStaticFirstEye(AssetTypeValueField tree, Variant[] variants,
            Variant source, Original2021StaticFirstEyeSourceData descriptor)
        {
            var mono = variants.SingleOrDefault(v => v.ProgramIndex == descriptor.MonoProgramIndex && !Added(v));
            Require(mono != null && mono.StageName == source.StageName && mono.Bucket == source.Bucket
                && mono.Bucket == descriptor.MonoPlayerBucket && mono.ParameterIndex == descriptor.MonoParameterIndex
                && ReferenceEquals(mono.Common, source.Common)
                && mono.Keywords.SequenceEqual(source.Keywords.Where(k => k != "STEREO_INSTANCING_ON"))
                && ((byte[])Member(mono.Program, "Bindings")).SequenceEqual((byte[])Member(source.Program, "Bindings")),
                "Static first-eye source differs from its report-bound paired MONO selector.");
            var pass = Items(Get(tree, "m_ParsedForm"), "m_SubShaders").SelectMany(sub => Items(sub, "m_Passes"))
                .Single(p => ReferenceEquals(Get(Get(p, source.StageName), "m_CommonParameters"), source.Common));
            var names = Items(pass, "m_NameIndices").ToDictionary(p => (long)Number(p, "second"), p => Get(p, "first").AsString);
            int stage = source.StageName == "progVertex" ? 1 : 0;
            var monoLayout = Invoke("Unity2021OriginalSourceLayout", "ReadWithSource", mono.Parameters, mono.Common, names, stage, false,
                (byte[])Member(mono.Program, "Dxbc"));
            var stereoLayout = Invoke("Unity2021OriginalSourceLayout", "ReadWithSource", source.Parameters, source.Common, names, stage, true,
                (byte[])Member(source.Program, "Dxbc"));
            var actual = (Original2021StaticFirstEyePlan)Invoke("Unity2021StaticFirstEyeProfile", "Read", monoLayout, stereoLayout);
            bool Same(Original2021StagePlan a, Original2021StagePlan b) => a.Stage == b.Stage && a.Stereo == b.Stereo
                && a.BaseBuffer == b.BaseBuffer && a.StructuredBufferRegister == b.StructuredBufferRegister
                && a.StructuredBufferByteStride == b.StructuredBufferByteStride && a.StereoBuffer == b.StereoBuffer
                && a.Samplers.SequenceEqual(b.Samplers) && a.Textures.Count == b.Textures.Count
                && a.Textures.Zip(b.Textures, (x, y) => x.Register == y.Register && x.Dimension == y.Dimension && x.StereoArray == y.StereoArray).All(same => same)
                && a.StereoBanks.Count == b.StereoBanks.Count && a.StereoBanks.Zip(b.StereoBanks,
                    (x, y) => x.SourceRow == y.SourceRow && x.TargetRow == y.TargetRow && x.RowCount == y.RowCount && x.IdentityScaleOffset == y.IdentityScaleOffset).All(same => same)
                && a.Buffers.Count == b.Buffers.Count
                && a.Buffers.Zip(b.Buffers, (x, y) => x.Register == y.Register && x.Rows == y.Rows
                    && x.ElementStrideRows == y.ElementStrideRows && x.ReadableMasks.SequenceEqual(y.ReadableMasks)).All(same => same);
            Require(Same(actual.Mono, descriptor.Plan.Mono) && Same(actual.Stereo, descriptor.Plan.Stereo),
                "Static first-eye descriptor differs from its exact native metadata.");
            Require(actual.PairedFields == null ? descriptor.Plan.PairedFields == null
                : descriptor.Plan.PairedFields != null && actual.PairedFields.Fields.Count == descriptor.Plan.PairedFields.Fields.Count
                    && actual.PairedFields.Fields.Zip(descriptor.Plan.PairedFields.Fields, (a, b) => a.MonoRegister == b.MonoRegister
                        && a.MonoRow == b.MonoRow && a.StereoRegister == b.StereoRegister && a.StereoRow == b.StereoRow
                        && a.Rows == b.Rows && a.Mask == b.Mask && a.EyeStrideRows == b.EyeStrideRows).All(same => same),
                "Static first-eye descriptor changes its complete paired native field associations.");
            return D3D11Original2021StaticFirstEyeSource.Convert((byte[])Member(mono.Program, "Dxbc"),
                (byte[])Member(source.Program, "Dxbc"), actual);
        }

        private static void AuthenticateOriginalOccurrences(AssetTypeValueField tree, Variant[] variants,
            ShaderRuntimeRequirement[] requirements, int marker, int entryCount)
        {
            var byRecord = variants.ToDictionary(variant => variant.Record);
            var subshaders = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            int associated = 0;
            int firstAddedProgram = entryCount - requirements.Length;
            Require(firstAddedProgram > 0 && variants.All(variant => variant.ParameterIndex < firstAddedProgram
                && (Added(variant) || variant.ProgramIndex < firstAddedProgram)),
                "Original 2021 additions must follow the complete retained program/parameter bank.");
            for (int sub = 0; sub < subshaders.Count; sub++)
            {
                var passes = Items(subshaders[sub], "m_Passes");
                for (int pass = 0; pass < passes.Count; pass++)
                foreach (string stageName in new[] { "progVertex", "progFragment" })
                {
                    var stage = Get(passes[pass], stageName);
                    var descriptors = requirements.Where(requirement => requirement.SubShaderIndex == sub
                        && requirement.PassIndex == pass && requirement.Original2021Source.Plan.Stage == (stageName == "progVertex" ? 1 : 0)).ToArray();
                    int occurrence = 0;
                    foreach (var bucket in Items(stage, "m_PlayerSubPrograms"))
                    {
                        var records = Items(bucket, "Array").Select(record => byRecord[record]).ToArray();
                        var originals = records.TakeWhile(record => !Added(record)).ToArray();
                        var additions = records.Skip(originals.Length).ToArray();
                        var sources = originals.Where(record => record.Keywords.Contains("STEREO_INSTANCING_ON")
                            && !record.Keywords.Contains("UNITY_SINGLE_PASS_STEREO")).ToArray();
                        Require(additions.All(Added) && sources.Length == additions.Length,
                            "Original 2021 owner requires one ordered addition for every preserved SPI record occurrence.");
                        for (int index = 0; index < sources.Length; index++)
                        {
                            Require(occurrence < descriptors.Length, "Original 2021 owner lacks its complete ordered source descriptors.");
                            var source = sources[index]; var added = additions[index];
                            var descriptor = descriptors[occurrence++].Original2021Source;
                            Require(ReferenceEquals(source.Common, added.Common) && source.StageName == stageName
                                && added.StageName == stageName && source.Bucket == added.Bucket && source.ParameterIndex == added.ParameterIndex
                                && source.Keywords.Concat(new[] { SupportContract.Keyword }).SequenceEqual(added.Keywords)
                                && descriptor.OriginalProgramIndex == source.ProgramIndex
                                && descriptor.OriginalParameterIndex == source.ParameterIndex && descriptor.OriginalPlayerBucket == source.Bucket
                                && added.ProgramIndex == firstAddedProgram + associated,
                                "Original 2021 addition differs from its exact owner/source/descriptor occurrence.");
                            long flags = Convert.ToInt64(Get(source.Record, "m_ShaderRequirements").AsObject);
                            if (descriptor.AppendedVertexLayer) flags |= 1L << 21;
                            Require(flags == Convert.ToInt64(Get(added.Record, "m_ShaderRequirements").AsObject)
                                && source.Record.Children.Count == added.Record.Children.Count
                                && source.Record.Children.Where(field => field.FieldName != "m_BlobIndex"
                                    && field.FieldName != "m_KeywordIndices" && field.FieldName != "m_ShaderRequirements")
                                    .All(field => field.WriteToByteArray(false).SequenceEqual(Get(added.Record, field.FieldName).WriteToByteArray(false)))
                                && Items(added.Record, "m_KeywordIndices").Select(field => field.AsInt).SequenceEqual(
                                    Items(source.Record, "m_KeywordIndices").Select(field => field.AsInt).Concat(new[] { marker })),
                                "Original 2021 added record changes metadata outside its proved source rewrite.");
                            added.OriginalVariant = source;
                            added.OriginalSource = descriptor;
                            associated++;
                        }
                    }
                    Require(occurrence == descriptors.Length, "Original 2021 owner has an extra or misplaced source descriptor.");
                }
            }
            Require(associated == requirements.Length && associated == variants.Count(Added),
                "Original 2021 occurrence ownership does not cover every addition and descriptor.");
        }

        private static bool Added(Variant variant) => variant.Keywords.Contains(SupportContract.Keyword) && variant.Keywords.Contains("STEREO_INSTANCING_ON");
        private static bool Instanced(string keyword) => keyword == "INSTANCING_ON" || keyword == "PROCEDURAL_INSTANCING_ON" || keyword == "DOTS_INSTANCING_ON";

        private static bool SupportedOriginalViewField(Field field)
        {
            if (field.Type != 0 || field.Count != 2) return false;
            switch (field.Name)
            {
                case "unity_StereoMatrixV": return field.Offset == 128 && field.Rows == 4 && field.Components == 4;
                case "unity_StereoMatrixVP": return field.Offset == 384 && field.Rows == 4 && field.Components == 4;
                case "unity_StereoWorldSpaceCameraPos": return field.Offset == 1024 && field.Rows == 0 && field.Components == 3;
                default: return false;
            }
        }

        private static IReadOnlyList<Original2021SourceBuffer> ValidateOriginalSourceMetadata(Variant variant, Dictionary<long, string> names)
        {
            Require(variant.OriginalSource.OriginalBufferViewReads.Count == 0,
                "Original constant-buffer view identity, origin, extent, bits and lifetime have no diagnostic provider.");
            // The pinned source reader keeps common and variant descriptors separate and validates every
            // declared word. This diagnostic view does not encode a replacement parameter payload.
            var layout = variant.Keywords.Contains("PROCEDURAL_INSTANCING_ON")
                ? Invoke("Unity2021OriginalSourceLayout", "ReadProcedural", variant.Parameters, variant.Common, names,
                    variant.OriginalSource.Plan.Stage, variant.OriginalSource.Plan.Stereo, (byte[])Member(variant.OriginalProgram, "Dxbc"))
                : Invoke("Unity2021OriginalSourceLayout", "ReadWithSource", variant.Parameters, variant.Common, names,
                    variant.OriginalSource.Plan.Stage, variant.OriginalSource.Plan.Stereo, (byte[])Member(variant.OriginalProgram, "Dxbc"));
            var sourceBuffers = (IReadOnlyList<Original2021SourceBuffer>)Member(layout, "Buffers");
            var sourceTextures = (IReadOnlyList<OriginalSpsSourceTexture>)Member(layout, "Textures");
            Require(sourceBuffers.Count == variant.OriginalSource.Buffers.Count
                && sourceBuffers.Zip(variant.OriginalSource.Buffers, SameSourceBuffer).All(same => same)
                && sourceTextures.Count == variant.OriginalSource.Textures.Count
                && sourceTextures.Zip(variant.OriginalSource.Textures, (a, b) => a.BindingName == b.BindingName
                    && a.Register == b.Register && a.UnityDimension == b.UnityDimension && a.SamplerRegister == b.SamplerRegister).All(same => same),
                "Original 2021 parameters differ from the complete report-bound source metadata.");
            return sourceBuffers;
        }

        private static IEnumerable<Buffer> ReadOriginalBuffers(Variant variant, Dictionary<long, string> names)
        {
            foreach (var group in ValidateOriginalSourceMetadata(variant, names))
            {
                bool instance = group.Fields.Any(f => f.StructureName != null)
                    || variant.OriginalSource.Plan.BaseBuffer == group.Register;
                if (instance)
                    Require(variant.Keywords.Contains("INSTANCING_ON") && variant.OriginalSource.Plan.BaseBuffer.HasValue,
                        "Original 2021 typed instance bank lacks its exact inactive selector: " + group.BindingName);
                var fields = instance ? System.Array.Empty<Field>() : group.Fields.Select(p =>
                {
                    int count = Math.Max(1, p.ArrayElements), rows = p.Rows == 4 ? 4 : 0;
                    Require(p.UnityNumericType == 0 && p.StructureName == null && p.Columns >= 1 && p.Columns <= 4
                        && (rows == 0 || p.Columns == 4) && count <= 4096 && p.ByteOffset >= 0 && p.ByteOffset % 4 == 0
                        && (long)p.ByteOffset + count * (rows == 4 ? 64 : count > 1 ? 16 : p.Columns * 4) <= group.VariantByteSize,
                        "Unsupported original 2021 diagnostic numeric layout: " + p.BindingName);
                    return new Field { Name = p.BindingName, Offset = p.ByteOffset, Components = p.Columns,
                        Rows = rows, Count = count, Type = p.UnityNumericType };
                }).ToArray();
                yield return new Buffer { Name = group.BindingName, Bytes = group.VariantByteSize, CommonBytes = group.CommonByteSize,
                    Fields = fields, DeferredOriginalInstancing = instance };
            }
        }

        private static bool SameSourceBuffer(Original2021SourceBuffer a, Original2021SourceBuffer b)
            => a.BindingName == b.BindingName && a.Register == b.Register && a.VariantByteSize == b.VariantByteSize
                && a.CommonByteSize == b.CommonByteSize && a.Fields.Count == b.Fields.Count
                && a.Fields.Zip(b.Fields, (x, y) => x.BindingName == y.BindingName && x.Common == y.Common
                    && x.UnityNumericType == y.UnityNumericType && x.Rows == y.Rows && x.Columns == y.Columns
                    && x.ArrayElements == y.ArrayElements && x.ByteOffset == y.ByteOffset && x.StructureName == y.StructureName
                    && x.StructureByteOffset == y.StructureByteOffset && x.StructureElements == y.StructureElements
                    && x.StructureStrideBytes == y.StructureStrideBytes).All(same => same);

        private static IEnumerable<Buffer> ReadBuffers(Variant variant, Dictionary<long, string> names, ShaderConversionReport report)
        {
            var groups = Sequence(Member(variant.Parameters, "Groups")).ToArray();
            if (Sequence(Member(groups[0], "Parameters")).Any() || Sequence(Member(groups[0], "Structures")).Any())
                throw new NotSupportedException("Controlled 2021 preview does not provide loose parameters.");
            foreach (string kind in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                if (Items(variant.Common, kind).Count != 0) throw new NotSupportedException("Controlled 2021 preview does not provide loose/buffer/UAV/inline-sampler metadata: " + kind);
            if (Sequence(Member(variant.Parameters, "Bindings")).Any(b => (int)Member(b, "Kind") != 1))
                throw new NotSupportedException("Controlled 2021 preview does not provide variant-owned non-buffer resources.");
            var commonBuffers = Items(variant.Common, "m_ConstantBuffers").ToDictionary(b => Name(b, names), StringComparer.Ordinal);
            var layoutCommon = variant.Common;
            var camera = commonBuffers.TryGetValue("UnityPerCamera", out var commonCamera) ? commonCamera : null;
            var cameraGroup = groups.Skip(1).SingleOrDefault(g => (string)Member(g, "Name") == "UnityPerCamera");
            if (camera != null && cameraGroup != null && Number(camera, "m_Size") != (int)Member(cameraGroup, "Size"))
            {
                // This existing conversion profile retains both extents. The isolated layout view
                // follows its stored 128-byte variant without rewriting the original 144-byte descriptor.
                var fields = Items(camera, "m_VectorParams");
                bool qualified = report.RuntimeRequirements.Any(r => r.Kind == "Unity2021OriginalSpiNativeTime")
                    && Number(camera, "m_Size") == 144 && (int)Member(cameraGroup, "Size") == 128
                    && Get(camera, "m_IsPartialCB").AsBool && !Sequence(Member(cameraGroup, "Parameters")).Any()
                    && !Sequence(Member(cameraGroup, "Structures")).Any() && Items(camera, "m_MatrixParams").Count == 0
                    && Items(camera, "m_StructParams").Count == 0 && fields.Count == 1
                    && Name(fields[0], names) == "_Time" && Number(fields[0], "m_Type") == 0 && Number(fields[0], "m_Dim") == 4
                    && Number(fields[0], "m_Index") == 0 && Number(fields[0], "m_ArraySize") == 0;
                if (!qualified) throw new NotSupportedException("Unsupported 2021 common/variant buffer extents; original composition requires its native provider.");
                layoutCommon = variant.Common.Clone();
                Get(Items(layoutCommon, "m_ConstantBuffers").Single(b => Name(b, names) == "UnityPerCamera"), "m_Size").AsInt = 128;
            }
            var layout = Invoke("Unity2021ConstantBufferLayout", "Read", variant.Parameters, layoutCommon, names);
            foreach (var group in Sequence(Member(layout, "Buffers")))
            {
                string name = (string)Member(group, "Name"); int size = (int)Member(group, "Size");
                Require(size > 0 && size <= 65536 && size % 16 == 0, "Invalid native preview buffer size: " + name);
                var fields = Sequence(Member(group, "Parameters")).Select(p =>
                {
                    int type = (int)Member(p, "Type"), rows = (int)Member(p, "Matrix") == 1 ? (int)Member(p, "Rows") : 0;
                    int components = (int)Member(p, "Columns"), count = Math.Max(1, (int)Member(p, "ArraySize")), offset = (int)Member(p, "Offset");
                    string fieldName = (string)Member(p, "Name");
                    Require(type == 0 && components >= 1 && components <= 4 && (rows == 0 || rows == 4) && count <= 4096
                        && offset >= 0 && offset % 4 == 0 && (long)offset + count * (rows == 4 ? 64 : count > 1 ? 16 : 4 * components) <= size,
                        "Unsupported numeric type, dimensions or bounds in native preview field " + fieldName);
                    return new Field { Name = fieldName, Offset = offset, Components = components, Rows = rows, Count = count, Type = type };
                }).ToArray();
                yield return new Buffer { Name = name, Bytes = size, CommonBytes = commonBuffers.TryGetValue(name, out var common) ? Number(common, "m_Size") : 0, Fields = fields };
            }
        }

        private static object Invoke(string typeName, string method, params object[] arguments)
        {
            var type = typeof(BundleConverter).Assembly.GetType("ShaderConversion." + typeName, true);
            var member = type.GetMethod(method, Members);
            if (member == null) throw new InvalidDataException("Pinned 2021 metadata parser lacks " + typeName + "." + method + ".");
            try { return member.Invoke(null, arguments); }
            catch (TargetInvocationException error)
            {
                if (error.InnerException.GetType().FullName == "ShaderConversion.UnsupportedShaderException")
                    throw new NotSupportedException("Pinned 2021 metadata layout is unsupported: " + error.InnerException.Message, error.InnerException);
                if (error.InnerException.GetType().FullName == "ShaderConversion.ShaderValidationException")
                    throw new InvalidDataException(error.InnerException.Message, error.InnerException);
                ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw;
            }
        }
        private static object Member(object value, string name) => value.GetType().GetField(name, Members)?.GetValue(value)
            ?? value.GetType().GetProperty(name, Members)?.GetValue(value) ?? throw new InvalidDataException("Pinned 2021 metadata parser lacks " + name + ".");
        private static IEnumerable<object> Sequence(object value) => ((IEnumerable)value).Cast<object>();
    }
}
