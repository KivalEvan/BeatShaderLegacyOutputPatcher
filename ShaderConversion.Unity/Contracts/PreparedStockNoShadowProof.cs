using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;

namespace ShaderConversion.Unity
{
    // CPU absence proof, not input delivery or renderer admission. One loaded artifact caches it.
    internal sealed class PreparedStockNoShadowProof
    {
        internal readonly PreparedRetainedStockCameraShader Shader;
        internal readonly bool CastingAbsent, ReceivingAbsent;
        internal readonly string CastingRejection, ReceivingRejection;
        private readonly IReadOnlyDictionary<string, object> evidence;
        internal PreparedStockNoShadowProof(PreparedRetainedStockCameraShader shader, bool casting, bool receiving,
            string castingRejection, string receivingRejection, string sourcePassSha256, string executionDomain, object[] programs, object[] contracts, IReadOnlyDictionary<string, int> properties)
        {
            Shader = shader; CastingAbsent = casting; ReceivingAbsent = receiving;
            CastingRejection = castingRejection; ReceivingRejection = receivingRejection;
            evidence = new Dictionary<string, object> {
                ["SerializedFile"] = shader.Report.SerializedFile, ["ShaderPathId"] = shader.Report.ShaderPathId,
                ["PrivateShaderPathId"] = shader.PrivateShaderPathId, ["SourceShaderSha256"] = shader.SourceShaderSha256,
                ["PrivateShaderSha256"] = shader.PrivateShaderSha256, ["SourcePassSha256"] = sourcePassSha256,
                ["Role"] = shader.Role.ToString(), ["HasTypedStereoSelection"] = shader.StereoSelection != null,
                ["HasStructuralOccurrences"] = shader.Report.StructuralStageOccurrences != null,
                ["HasNativeRole"] = shader.NativeRole != null, ["HasCaptureRole"] = shader.CaptureRole != null,
                ["RequiresCameraDepth"] = shader.RequiresCameraDepth,
                ["CastingAbsent"] = casting, ["ReceivingAbsent"] = receiving,
                ["CastingRejection"] = castingRejection, ["ReceivingRejection"] = receivingRejection,
                ["ExecutionDomain"] = executionDomain,
                ["PropertyTypes"] = properties, ["Programs"] = programs, ["Contracts"] = contracts, ["GrantsRendererAdmission"] = false };
        }
        internal IReadOnlyDictionary<string, object> Evidence() => evidence;
    }

    public sealed partial class PreviewMonoShaderContract
    {
        private sealed class StockNoShadowRead
        {
            internal bool CastingAbsent, ReceivingAbsent;
            internal string CastingRejection, ReceivingRejection, SourcePassSha256, ExecutionDomain;
            internal IReadOnlyDictionary<string, int> PropertyTypes;
            internal readonly List<object> Programs = new List<object>(), Contracts = new List<object>();
        }
        internal static PreparedStockNoShadowProof ReadStockNoShadowProof(PreparationArchive archive, PreparedRetainedStockCameraShader shader)
        {
            var capture = shader.CaptureRole;
            var camera = capture?.CurrentCameraClosure?.Proof;
            bool exactCapture = shader.Role == RetainedStockCameraShaderRole.PreparedNamedCapture && camera != null
                && ReferenceEquals(camera.Report, shader.Report) && camera.SourceShaderSha256 == shader.SourceShaderSha256
                && camera.PrivateShaderSha256 == shader.PrivateShaderSha256;
            if (exactCapture && camera.HasShadowlessPackedDraw)
            {
                // The camera proof already covers the exact complete source and private trees.
                return new PreparedStockNoShadowProof(shader, true, true, null, null, capture.Capture.OrdinaryPassSha256,
                    "Replayed MONO/SPI packed capture with unchanged draw programs",
                    shader.ProgramEnvelopeSha256.ToArray(), new object[] { capture.Capture.CapturePassSha256 }, null);
            }
            var proof = new StockNoShadowRead();
            try
            {
                bool named = exactCapture && camera.HasUnchangedNamedDraw && capture.Capture.Named
                    && capture.SceneColorSource == PreviewSceneColorSource.UrpOpaqueTexture
                    && shader.StereoSelection == null;
                int draw = named ? 1 : 0;
                if (!named && shader.Role != RetainedStockCameraShaderRole.OrdinaryCamera)
                    throw new NotSupportedException("No-shadow proof needs the exact ordinary-camera stock role.");
                if (shader.NativeRole != null || shader.TrailOnly) throw new NotSupportedException("Native-authored stock inputs have a separate owner.");
                if (!named && shader.CaptureRole != null) throw new NotSupportedException("Named-capture stock inputs have a separate owner.");
                WithMaterialTree(archive, shader.Report, (tree, assets, manager) =>
                {
                    if (PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness)) != shader.SourceShaderSha256)
                        throw new InvalidDataException("No-shadow source differs from its prepared exact Shader identity.");
                    if (shader.StereoSelection != null && (!ReferenceEquals(shader.StereoSelection.Report, shader.Report)
                        || shader.StereoSelection.SourceShaderSha256 != shader.SourceShaderSha256))
                        throw new InvalidDataException("No-shadow typed mode differs from its prepared exact Shader/report identity.");
                    var form = Get(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
                    if (subs.Count != 1 || Items(subs[0], "m_Passes").Count != draw + 1
                        || Items(tree, "m_Dependencies").Count != 0 || Items(form, "m_Dependencies").Count != 0
                        || !string.IsNullOrEmpty(Get(form, "m_FallbackName").AsString))
                        throw new NotSupportedException("No-caster proof needs the complete sole subshader/pass with no dependency or fallback reachability.");
                    var pass = Items(subs[0], "m_Passes")[draw];
                    if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6
                        || !string.IsNullOrEmpty(Get(pass, "m_UseName").AsString) || !string.IsNullOrEmpty(Get(pass, "m_TextureName").AsString)
                        || new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.Any(stage =>
                            pass.Children.Any(field => field.FieldName == stage) && Items(Get(pass, stage), "m_SubPrograms").Count != 0))
                        throw new NotSupportedException("No-caster proof found an unowned pass or stage instead of one ordinary vertex/fragment color pass.");
                    proof.SourcePassSha256 = PreviewCameraCaptureArtifact.Hash(pass.WriteToByteArray(assets.file.Header.Endianness));
                    if (shader.StereoSelection != null && proof.SourcePassSha256 != shader.StereoSelection.SourcePassSha256)
                        throw new InvalidDataException("No-shadow pass differs from its complete authenticated mode receipt.");
                    proof.CastingAbsent = true;
                    try
                    {
                        var depth = shader.DepthInput;
                        if (depth != null && (!ReferenceEquals(depth.Report, shader.Report)
                            || !ReferenceEquals(depth.StereoSelection, shader.StereoSelection)))
                            throw new InvalidDataException("Camera depth belongs to another stock selection.");
                        if (!HasNoNonModifiableTextures(tree)) throw new NotSupportedException("The source has nonmodifiable texture ownership outside the ordinary no-shadow certificate.");
                        var properties = ReadNativeMaterialPropertyTypes(form);
                        proof.PropertyTypes = properties.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                        var programs = ReadCaptureVariantPrograms(tree, assets);
                        var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                        bool legacy = UsesLegacyKeywordSchema(tree);
                        var stages = StockNoShadowOccurrences(shader, pass, assets.file.Metadata.UnityVersion, programs, names, legacy, draw);
                        proof.ExecutionDomain = shader.StereoSelection != null ? "Authenticated typed MONO/SPI occurrences" : "Authenticated complete structural-replay MONO/SPI occurrences";
                        var forbidden = stages.SelectMany(stage => stage.Keywords).FirstOrDefault(keyword => !NoShadowSelector(keyword));
                        if (forbidden != null) throw new NotSupportedException("The complete compatible selector domain includes shadow/lighting/instancing feature " + forbidden + ".");
                        foreach (bool mono in new[] { false, true })
                        {
                            var selected = stages.Where(stage => stage.Mono == mono).ToArray();
                            foreach (string stageName in new[] { "progVertex", "progFragment" })
                            {
                                var records = Items(Get(pass, stageName), "m_SubPrograms");
                                var actual = Enumerable.Range(0, records.Count).Where(index => Keywords(records[index], names, legacy).Contains(SupportContract.Keyword)
                                    && Keywords(records[index], names, legacy).Contains("STEREO_INSTANCING_ON") != mono).ToArray();
                                var expected = selected.Where(stage => "prog" + stage.Stage == stageName).Select(stage => stage.AddedRecordIndex).ToArray();
                                if (expected.Length == 0 || expected.Distinct().Count() != expected.Length || !new HashSet<int>(actual).SetEquals(expected))
                                    throw new NotSupportedException("The complete " + (mono ? "MONO" : "SPI") + " " + stageName + " record domain differs from its exact typed occurrences.");
                            }
                            // Read the complete admitted mode, preserving distinct metadata/tier
                            // occurrences even when they share a program blob.
                            var contract = ReadTree(tree, shader.Report, legacy, draw,
                                nativeMaterialGroup: NativeMaterialGroup.TypedGlobals, captureMono: mono, cameraCapture: capture?.Capture);
                            contract.NativeMaterialGlobals = NativeMaterialGroup.TypedGlobals;
                            proof.Contracts.Add(StockNoShadowContractEvidence(contract, mono));
                            if (named && contract.LightMode.Length != 0 && !contract.LightMode.Equals("Always", StringComparison.OrdinalIgnoreCase)
                                && !contract.LightMode.Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase))
                                throw new NotSupportedException("Named capture has an unproved lighting role.");
                            if (!contract.HasNonInstancedViewer || contract.PassIndex != draw || contract.PrimaryPassCount != draw + 1
                                || !ReferenceEquals(contract.Capture, capture?.Capture) || contract.Tessellation != null || contract.NativeScheduling != null
                                || contract.TriangleGeometryStage || contract.RequiresNativeGlobalArrayProvider || contract.CurrentBloomFog
                                || contract.CurrentCameraViewport0Diagnostic || contract.Original2021DiagnosticView || contract.NativeReflection != null)
                                throw new NotSupportedException((mono ? "MONO" : "SPI") + " complete selected input contract has an unowned geometry/capture/array/lighting service; see its captured banks/fields.");
                            foreach (var bank in contract.Buffers)
                                if (bank.DeferredOriginalInstancing || !StockNoShadowBankIsOwned(shader, bank, properties))
                                    throw new NotSupportedException("Unowned selected CB bank in " + (mono ? "MONO" : "SPI") + ": " + bank.Name + ".");
                            var dimensions = ReadMaterialTextureDefaults(tree, new[] { contract }, includeConsumedTextures: true);
                            bool foundDepth = false, foundCapture = false;
                            foreach (var texture in contract.Textures)
                            {
                                if (named && texture.Name == capture.Capture.TextureName)
                                {
                                    if (foundCapture || texture.Dimension != 2 || texture.OptionalNativeGlobal
                                        || texture.CurrentCaptureArrayDepth != null || properties.ContainsKey(texture.Name))
                                        throw new NotSupportedException("Selected scene color differs from the named capture.");
                                    foundCapture = true;
                                    continue;
                                }
                                // The depth receipt proves the sole fragment binding, sampler and
                                // absence of material overrides. Still check every executable below.
                                if (depth != null && texture.Name == PreparedRetainedStockDepthInput.TextureName)
                                {
                                    if (foundDepth || texture.Dimension != (mono ? 2 : 5) || texture.OptionalNativeGlobal
                                        || texture.CurrentCaptureArrayDepth != null || properties.ContainsKey(texture.Name))
                                        throw new NotSupportedException("Selected camera depth does not match the retained input.");
                                    foundDepth = true;
                                    continue;
                                }
                                if (texture.OptionalNativeGlobal || texture.UsesCurrentCameraArrayDepth || texture.CurrentCaptureArrayDepth != null
                                    || !properties.TryGetValue(texture.Name, out int type) || type != 4
                                    || !dimensions.TryGetValue(texture.Name, out var declared) || declared.Dimension != texture.Dimension)
                                    throw new NotSupportedException("Unowned selected texture/dimension in " + (mono ? "MONO" : "SPI") + ": " + texture.Name + ".");
                            }
                            if (named && !foundCapture)
                                throw new NotSupportedException("Selected mode lost its retained named capture.");
                            if (depth != null && !foundDepth)
                                throw new NotSupportedException("Selected mode lost its retained camera depth input.");
                            foreach (var stage in selected)
                            {
                                string stageName = "prog" + stage.Stage; int index = stage.AddedProgramIndex;
                                var records = Items(Get(pass, stageName), "m_SubPrograms");
                                int recordIndex = stage.AddedRecordIndex;
                                if (recordIndex < 0 || recordIndex >= records.Count || Number(records[recordIndex], "m_BlobIndex") != index
                                    || PreviewCameraCaptureArtifact.Hash(records[recordIndex].WriteToByteArray(false)) != stage.AddedRecordSha256)
                                    throw new NotSupportedException("Selected program lost its exact typed stage/tier occurrence: " + stageName + "/" + recordIndex + ".");
                                var record = records[recordIndex];
                                var dxbc = ShaderMetadataAccess.ParseProgram(programs[index]).Dxbc;
                                var dxbcHash = PreviewCameraCaptureArtifact.Hash(dxbc);
                                var row = new Dictionary<string, object> { ["Stage"] = stage.Stage, ["OriginalMode"] = stage.Mode,
                                    ["HardwareTier"] = stage.HardwareTier, ["OriginalProgramIndex"] = stage.OriginalProgramIndex,
                                    ["OriginalRecordSha256"] = stage.OriginalRecordSha256, ["OriginalProgramSha256"] = stage.OriginalProgramSha256, ["OriginalDxbcSha256"] = stage.OriginalDxbcSha256,
                                    ["AddedProgramIndex"] = index, ["AddedRecordIndex"] = recordIndex, ["AddedRecordSha256"] = stage.AddedRecordSha256,
                                    ["AddedProgramSha256"] = PreviewCameraCaptureArtifact.Hash(programs[index]), ["AddedDxbcSha256"] = dxbcHash };
                                proof.Programs.Add(row);
                                Func<bool> linkedFragmentEye = !mono && stage.Stage == "Fragment"
                                    ? () => StockFragmentEyeLinked(shader, pass, stages, stage, programs, names, legacy)
                                    : null;
                                var captureEye = !named || mono ? null : camera.Occurrences.SingleOrDefault(item =>
                                    item.ProgramIndex == index && item.RecordIndex == recordIndex
                                    && item.Stage == (stage.Stage == "Vertex" ? 1 : 0) && item.ProgramSha256 == dxbcHash);
                                bool owned = NativeProgramInputsAreOwned(dxbc, record, names, contract, out var rejection,
                                    (bank, field) => StockNoShadowFieldIsOwned(shader, bank, field, properties), closedInputs: true,
                                    linkedFragmentEye: linkedFragmentEye, captureEye: captureEye);
                                row["ReadProofPassed"] = owned; row["FirstRejection"] = rejection;
                                if (!owned) throw new NotSupportedException(stageName + "/" + index + " (" + stage.Mode + ", tier " + stage.HardwareTier + "): " + rejection);
                            }
                        }
                        proof.ReceivingAbsent = true;
                    }
                    catch (Exception error) when (error is NotSupportedException || error is InvalidDataException)
                    { proof.ReceivingRejection = error.Message; }
                    return true;
                });
            }
            catch (Exception error) when (error is NotSupportedException || error is InvalidDataException)
            { proof.CastingRejection = proof.ReceivingRejection = error.Message; }
            return new PreparedStockNoShadowProof(shader, proof.CastingAbsent, proof.ReceivingAbsent,
                proof.CastingRejection, proof.ReceivingRejection, proof.SourcePassSha256, proof.ExecutionDomain, proof.Programs.ToArray(), proof.Contracts.ToArray(), proof.PropertyTypes);
        }

        private sealed class StockNoShadowOccurrence
        {
            internal string Stage, Mode, OriginalRecordSha256, OriginalProgramSha256, OriginalDxbcSha256, AddedRecordSha256;
            internal bool Mono;
            internal int HardwareTier, OriginalProgramIndex, AddedProgramIndex, AddedRecordIndex;
            internal string[] Keywords;
        }

        private static StockNoShadowOccurrence[] StockNoShadowOccurrences(PreparedRetainedStockCameraShader shader,
            AssetTypeValueField pass, string version, byte[][] programs,
            Dictionary<long, string> names, bool legacy, int draw)
        {
            if (shader.StereoSelection != null)
            {
                var stages = shader.StereoSelection.Modes.Stages.Where(stage => stage.CompatibilityStage != null).ToArray();
                if (stages.Length == 0 || stages.Any(stage => stage.SubShaderIndex != 0 || stage.PassIndex != 0
                    || stage.Stage != "Vertex" && stage.Stage != "Fragment"
                    || stage.Mode != OriginalShaderStereoMode.Mono && stage.Mode != OriginalShaderStereoMode.Sps))
                    throw new NotSupportedException("The typed receipt has no complete ordinary compatible MONO/SPI execution domain.");
                return stages.Select(stage => new StockNoShadowOccurrence {
                    Stage = stage.Stage, Mode = stage.Mode.ToString(), Mono = stage.Mode == OriginalShaderStereoMode.Mono,
                    HardwareTier = stage.HardwareTier, OriginalProgramIndex = stage.OriginalProgramIndex,
                    OriginalRecordSha256 = stage.OriginalRecordSha256, OriginalProgramSha256 = stage.OriginalProgramSha256,
                    OriginalDxbcSha256 = stage.OriginalDxbcSha256, AddedProgramIndex = stage.CompatibilityStage.AddedProgramIndex,
                    AddedRecordIndex = stage.CompatibilityStage.AddedRecordIndex, AddedRecordSha256 = stage.CompatibilityStage.AddedRecordSha256,
                    Keywords = stage.GlobalKeywords.Concat(stage.LocalKeywords).ToArray() }).ToArray();
            }

            var structural = shader.Report.StructuralStageOccurrences;
            if (structural == null) throw new NotSupportedException("Ordinary stock has neither a typed mode receipt nor structural append-occurrence provenance.");
            // A null-stereo ordinary shader can only be created after VerifyStructuralReplay
            // succeeds. The caller's exact source-tree hash above and the stored envelope
            // hashes bind that factory proof to this archive and serialized engine version.
            if (structural.FormatVersion != 1 || structural.SourceUnityVersion != version
                || shader.Report.OriginalProgramCount <= 0 || programs.Length != shader.Report.OutputProgramCount
                || !programs.Select(PreviewCameraCaptureArtifact.Hash).SequenceEqual(shader.ProgramEnvelopeSha256)
                || structural.Stages.Count != shader.Report.StageConversions.Count
                || structural.Stages.Count != programs.Length - shader.Report.OriginalProgramCount)
                throw new InvalidDataException("Structural stock lost its prepared version, program table or append-occurrence lineage.");
            if (structural.Stages.Count == 0 || structural.Stages.Any(stage => stage.SubShaderIndex != 0 || stage.PassIndex != draw
                || stage.Stage != "Vertex" && stage.Stage != "Fragment"))
                throw new NotSupportedException("Structural replay has no complete sole-pass vertex/fragment occurrence domain.");
            return structural.Stages.Select((stage, at) => {
                var conversion = shader.Report.StageConversions[at];
                var records = Items(Get(pass, "prog" + stage.Stage), "m_SubPrograms");
                if (conversion == null || conversion.Stage != stage.Stage || conversion.StereoInstancing != stage.StereoInstancing
                    || conversion.OriginalProgramIndex != stage.OriginalProgramIndex
                    || stage.OriginalProgramIndex < 0 || stage.OriginalProgramIndex >= shader.Report.OriginalProgramCount
                    || stage.AddedProgramIndex != shader.Report.OriginalProgramCount + at
                    || stage.OriginalRecordIndex < 0 || stage.OriginalRecordIndex >= stage.AddedRecordIndex
                    || stage.AddedRecordIndex >= records.Count)
                    throw new InvalidDataException("Structural stock occurrence lost its ordered source/added association.");
                var original = records[stage.OriginalRecordIndex]; var added = records[stage.AddedRecordIndex];
                string originalDxbc = PreviewCameraCaptureArtifact.Hash(ShaderMetadataAccess.ParseProgram(programs[stage.OriginalProgramIndex]).Dxbc);
                string addedDxbc = PreviewCameraCaptureArtifact.Hash(ShaderMetadataAccess.ParseProgram(programs[stage.AddedProgramIndex]).Dxbc);
                if (Number(original, "m_BlobIndex") != stage.OriginalProgramIndex || Number(added, "m_BlobIndex") != stage.AddedProgramIndex
                    || PreviewCameraCaptureArtifact.Hash(original.WriteToByteArray(false)) != stage.OriginalRecordSha256
                    || PreviewCameraCaptureArtifact.Hash(added.WriteToByteArray(false)) != stage.AddedRecordSha256
                    || originalDxbc != conversion.OriginalProgramSha256 || addedDxbc != conversion.OutputProgramSha256)
                    throw new InvalidDataException("Structural stock occurrence changed its exact source/added record or executable.");
                return new StockNoShadowOccurrence {
                    Stage = stage.Stage, Mode = stage.StereoInstancing ? "Sps" : "Mono", Mono = !stage.StereoInstancing,
                    HardwareTier = Number(added, "m_ShaderHardwareTier"), OriginalProgramIndex = stage.OriginalProgramIndex,
                    OriginalRecordSha256 = stage.OriginalRecordSha256,
                    OriginalProgramSha256 = PreviewCameraCaptureArtifact.Hash(programs[stage.OriginalProgramIndex]),
                    OriginalDxbcSha256 = originalDxbc,
                    AddedProgramIndex = stage.AddedProgramIndex, AddedRecordIndex = stage.AddedRecordIndex,
                    AddedRecordSha256 = stage.AddedRecordSha256,
                    Keywords = Keywords(original, names, legacy).Concat(Keywords(added, names, legacy)).ToArray() };
            }).ToArray();
        }

        private sealed class StockEyePeer
        {
            internal StockNoShadowOccurrence Occurrence;
            internal int Tier, Model;
            internal string[] Global, Local;
        }

        // The stock factory has already authenticated structural replay for this exact
        // report/source/program table. This joins all possible selected SPI peers before
        // the fragment walker may treat the rasterizer layer as a bounded eye input.
        private static bool StockFragmentEyeLinked(PreparedRetainedStockCameraShader shader, AssetTypeValueField pass,
            StockNoShadowOccurrence[] stages, StockNoShadowOccurrence fragment, byte[][] programs,
            Dictionary<long, string> names, bool legacy)
        {
            var candidates = stages.Where(stage => !stage.Mono).Select(stage => {
                var record = Items(Get(pass, "prog" + stage.Stage), "m_SubPrograms")[stage.AddedRecordIndex];
                int model = Number(record, "m_GpuProgramType") - (stage.Stage == "Vertex" ? 15 : 17);
                return new StockEyePeer { Occurrence = stage, Tier = Number(record, "m_ShaderHardwareTier"), Model = model,
                    Global = Items(record, legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(key => names[key.AsInt]).ToArray(),
                    Local = legacy ? Array.Empty<string>() : Items(record, "m_LocalKeywordIndices").Select(key => names[key.AsInt]).ToArray() };
            }).ToArray();
            if (candidates.Length == 0 || candidates.Any(peer => peer.Model < 0 || peer.Model > 1
                || peer.Tier != peer.Occurrence.HardwareTier)) return false;
            var vertices = candidates.Where(peer => peer.Occurrence.Stage == "Vertex").ToArray();
            var fragments = candidates.Where(peer => peer.Occurrence.Stage == "Fragment").ToArray();
            if (vertices.Length == 0 || fragments.Length == 0) return false;
            var global = new HashSet<string>(vertices.SelectMany(peer => peer.Global), StringComparer.Ordinal);
            global.IntersectWith(fragments.SelectMany(peer => peer.Global));
            var local = new HashSet<string>(vertices.SelectMany(peer => peer.Local), StringComparer.Ordinal);
            local.IntersectWith(fragments.SelectMany(peer => peer.Local));
            string Keys(IEnumerable<string> keys, HashSet<string> shared)
                => string.Concat(keys.Where(shared.Contains).OrderBy(key => key, StringComparer.Ordinal)
                    .Select(key => key.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + key));
            string Key(StockEyePeer peer) => peer.Tier.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/"
                + peer.Model.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" + Keys(peer.Global, global) + "/" + Keys(peer.Local, local);
            var groups = candidates.GroupBy(Key, StringComparer.Ordinal).ToArray();
            if (groups.Any(group => !group.Any(peer => peer.Occurrence.Stage == "Vertex")
                || !group.Any(peer => peer.Occurrence.Stage == "Fragment"))) return false;
            var fragmentPeer = fragments.SingleOrDefault(peer => ReferenceEquals(peer.Occurrence, fragment));
            if (fragmentPeer == null) return false;
            var selectedGroup = groups.Single(group => group.Any(peer => ReferenceEquals(peer, fragmentPeer)));
            bool Replayed(StockEyePeer peer)
            {
                int at = peer.Occurrence.AddedProgramIndex - shader.Report.OriginalProgramCount;
                var occurrences = shader.Report.StructuralStageOccurrences?.Stages;
                if (occurrences == null || at < 0 || at >= occurrences.Count || at >= shader.Report.StageConversions.Count) return false;
                var occurrence = occurrences[at]; var conversion = shader.Report.StageConversions[at];
                if (occurrence == null || conversion == null || !occurrence.StereoInstancing || !conversion.StereoInstancing
                    || occurrence.Stage != peer.Occurrence.Stage || conversion.Stage != occurrence.Stage
                    || occurrence.AddedProgramIndex != peer.Occurrence.AddedProgramIndex
                    || occurrence.AddedRecordIndex != peer.Occurrence.AddedRecordIndex
                    || occurrence.AddedRecordSha256 != peer.Occurrence.AddedRecordSha256
                    || occurrence.OriginalProgramIndex != peer.Occurrence.OriginalProgramIndex
                    || conversion.OriginalProgramIndex != occurrence.OriginalProgramIndex
                    || conversion.EyeInputRegister < 0 || occurrence.Stage == "Vertex" && conversion.EyeOutputRegister < 0)
                    return false;
                var code = ShaderMetadataAccess.ParseProgram(programs[occurrence.AddedProgramIndex]).Dxbc;
                return PreviewCameraCaptureArtifact.Hash(code) == conversion.OutputProgramSha256;
            }
            if (!Replayed(fragmentPeer)) return false;
            var pixel = ShaderMetadataAccess.ParseProgram(programs[fragment.AddedProgramIndex]).Dxbc;
            foreach (var vertex in selectedGroup.Where(peer => peer.Occurrence.Stage == "Vertex"))
            {
                if (!Replayed(vertex)) return false;
                var code = ShaderMetadataAccess.ParseProgram(programs[vertex.Occurrence.AddedProgramIndex]).Dxbc;
                if (!Core.D3D11MonoToSpiRetargeter.ValidateNativeFieldEyeLink(code, pixel).Success) return false;
            }
            return true;
        }

        private static bool StockNoShadowBankIsOwned(PreparedRetainedStockCameraShader shader, Buffer bank,
            IReadOnlyDictionary<string, int> properties)
        {
            if (bank.Name == "UnityPerDraw")
                return (bank.Bytes == 160 || bank.Bytes == 176) && PreviewNativePerDrawPrefix.Matches(bank, bank.Bytes,
                    PreviewNativePerDrawPrefix.Fields.ObjectToWorld,
                    PreviewNativePerDrawPrefix.Fields.WorldToObject | PreviewNativePerDrawPrefix.Fields.WorldTransformParams);
            if (bank.Name == "UnityStereoEyeIndex") return PreparedParticleTrailInputs.HasUnreadEyeIndexLayout(bank);
            if (bank.Name == "$Globals") return true; // Every consumed field still needs exact authored typing below.
            var stereo = NativeSoleCameraBufferSchema.StereoPlan();
            if (bank.Name == stereo.SourceBufferName)
                return bank.Bytes == stereo.ByteSize && !properties.ContainsKey(bank.Name)
                    && bank.Fields.All(field => !properties.ContainsKey(field.Name) && stereo.Parameters.Any(parameter => StockNoShadowParameterMatches(field, parameter)));
            if (shader.CaptureRole?.CurrentCameraClosure.Supplies(bank) == true)
                return !properties.ContainsKey(bank.Name) && bank.Fields.All(field => !properties.ContainsKey(field.Name));
            return (shader.CaptureRole == null ? shader.CameraBufferPlans : shader.Report.RuntimeBufferPlans).Any(plan => plan.BindingName == bank.Name && plan.ByteSize == bank.Bytes
                && SupportContract.ValidatePlan(plan, out _));
        }

        private static bool StockNoShadowFieldIsOwned(PreparedRetainedStockCameraShader shader, Buffer bank, Field field,
            IReadOnlyDictionary<string, int> properties)
        {
            if (bank.Name == "UnityPerDraw") return true; // The complete native prefix was authenticated above.
            if (bank.Name == "UnityStereoEyeIndex") return false; // Keep the existing explicit unread-bank obligation.
            var stereo = NativeSoleCameraBufferSchema.StereoPlan();
            if (bank.Name == stereo.SourceBufferName) return stereo.Parameters.Any(parameter => StockNoShadowParameterMatches(field, parameter));
            if (bank.Name == "$Globals") return !field.Name.StartsWith("unity_", StringComparison.Ordinal)
                && !PreviewMonoBindings.IsCurrentInput(field.Name, true) && IsAuthoredNativeMaterialField(field, properties);
            return (shader.CaptureRole == null ? shader.CameraBufferPlans : shader.Report.RuntimeBufferPlans).Where(plan => plan.BindingName == bank.Name && plan.ByteSize == bank.Bytes)
                .SelectMany(plan => plan.Parameters).Any(parameter => StockNoShadowSemantic(parameter.Semantic)
                    && StockNoShadowParameterMatches(field, parameter));
        }

        private static bool StockNoShadowParameterMatches(Field field, RuntimeBufferParameter parameter)
            => parameter.Semantic == field.Name && parameter.ByteOffset == field.Offset && parameter.ComponentCount == field.Components
                && parameter.MatrixRows == field.Rows && parameter.ArrayCount == field.ArraySize
                && field.Count == (parameter.ArrayCount == 0 ? 1 : parameter.ArrayCount) && (int)parameter.NumericType == field.Type;

        private static bool StockNoShadowSemantic(string name)
            => name == "_Time" || name == "_SinTime" || name == "_CosTime" || name == "unity_DeltaTime"
                || name == "_WorldSpaceCameraPos" || name == "_ProjectionParams" || name == "_ScreenParams" || name == "_ZBufferParams" || name == "unity_OrthoParams"
                || name == "unity_MatrixV" || name == "unity_MatrixInvV" || name == "unity_MatrixVP" || name == "unity_StereoEyeIndex";

        private static object StockNoShadowContractEvidence(PreviewMonoShaderContract contract, bool mono)
            => new { Mode = mono ? "MONO" : "SPI", contract.PassIndex, contract.LightMode,
                Buffers = contract.Buffers.Select(buffer => new { buffer.Name, buffer.Bytes, buffer.DeferredOriginalInstancing,
                    Fields = buffer.Fields.Select(field => new { field.Name, field.Offset, field.Components, field.Rows, field.Count, field.Type, field.UnreadByProgram }).ToArray() }).ToArray(),
                Textures = contract.Textures.Select(texture => new { texture.Name, texture.Dimension, texture.OptionalNativeGlobal, texture.UsesCurrentCameraArrayDepth }).ToArray() };
    }
}
