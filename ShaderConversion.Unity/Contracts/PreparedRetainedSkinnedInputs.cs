using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using UnityEngine;
using UnityEngine.Rendering;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    // Admission-only source/program proof. Native RendererList keeps the original
    // SMR's deformation and absent bindings; this receipt supplies no vertex values.
    internal sealed class PreparedRetainedSkinnedInputs
    {
        private static readonly string[] ForbiddenSourceKeywords = { "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON", "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "STEREO_INSTANCING_ON" };
        internal readonly RetainedStockMaterialUse Use;
        internal readonly PreviewMonoShaderContract Spi, Mono;
        internal readonly RuntimeBufferPlan[] Plans;
        internal readonly PreviewMaterialPassSet Capture;
        internal readonly PreparedRetainedCameraSkinnedProof RetainedCamera;
        internal bool IsServiceFree => Use.Shader.PreparedShader.Role == RetainedStockCameraShaderRole.ServiceFreeCompanion;
        internal bool HasAuthoredPrimary => RetainedCamera != null;
        internal bool IsTransparent => Capture != null || queue > RenderQueueRange.opaque.upperBound;
        internal int ExecutionQueue => Capture != null ? Math.Max(queue, RenderQueueRange.transparent.lowerBound) : queue;
        private readonly string[] bufferNames;
        private readonly int originalLod, privateLod, globalLod, queue;
        private PreparedRetainedSkinnedInputs(RetainedStockMaterialUse use, PreviewMonoShaderContract spi, PreviewMonoShaderContract mono,
            PreviewMaterialPassSet capture = null, PreparedRetainedCameraSkinnedProof retainedCamera = null)
        {
            Use = use; Spi = spi; Mono = mono; Capture = capture; RetainedCamera = retainedCamera;
            Plans = capture == null ? use.Shader.PreparedShader.CameraBufferPlans.ToArray() : Array.Empty<RuntimeBufferPlan>();
            bufferNames = new[] { spi, mono }.Where(contract => contract != null).SelectMany(contract => contract.Buffers).Select(bank => bank.Name)
                .Concat(retainedCamera?.BufferNames ?? Array.Empty<string>())
                .Concat(Plans.SelectMany(plan => new[] { plan.SourceBufferName, plan.BindingName }))
                .Concat(capture == null ? Array.Empty<string>() : new[] { "UnityStereoGlobals" })
                .Concat(new[] { "$Globals", "UnityPerDraw", "UnityStereoViewBuffer", "UnityStereoEyeIndex" }).Distinct(StringComparer.Ordinal).ToArray();
            originalLod = use.Shader.OriginalShader.maximumLOD; privateLod = use.Shader.PrivateShader.maximumLOD; globalLod = Shader.globalMaximumLOD;
            queue = use.Source.renderQueue;
        }
        internal static PreparedRetainedSkinnedInputs Read(byte[] archive, RetainedStockMaterialUse use)
        {
            use.Validate();
            if (use.CaptureOwner != null) return ReadCapture(use);
            // A current material has no retained Shader. Let the planner try its current owner.
            if (use.Current != null)
                throw new NotSupportedException("Current skinned materials require a current renderer array owner.");
            var prepared = use.Shader.PreparedShader;
            if (prepared.Role == RetainedStockCameraShaderRole.ServiceFreeCompanion)
            {
                prepared.ServiceFreeRole.ValidateReport(use.Shader.Report);
                var companion = new PreparedRetainedSkinnedInputs(use, null, null);
                companion.ValidateLive(); return companion;
            }
            if (prepared.Role == RetainedStockCameraShaderRole.RetainedCamera || prepared.StructuralPrimary != null)
            {
                if (use.NativeContract != null || use.RequiresCameraDepth || prepared.NativeRole != null || prepared.StereoSelection != null)
                    throw new NotSupportedException("Retained camera skinned arrays need a proven primary pass without another input or selection role.");
                var proof = ReadRetainedCameraSkinnedProof(archive, use);
                var retained = new PreparedRetainedSkinnedInputs(use, null, null, retainedCamera: proof);
                retained.ValidateLive(); return retained;
            }
            if (use.NativeContract != null || use.RequiresCameraDepth || prepared.NativeRole != null
                || prepared.Role != RetainedStockCameraShaderRole.OrdinaryCamera || prepared.StereoSelection == null)
                throw new NotSupportedException("Retained skinned arrays need an exact typed ordinary or retained-camera MONO/SPI projection; current, depth and native-authored roles need their own skinned owner.");
            var contracts = ReadRetainedSkinnedContracts(archive, use);
            using (var inheritance = new PreviewNativeVertexInputInheritance()) contracts[0] = inheritance.Apply(archive, contracts[0]);
            if (contracts[0].NativeVertexInputInheritance?.Matches(contracts[0]) != true
                || contracts[1].NativeVertexInputInheritance?.Matches(contracts[1]) != true
                || !PreviewMonoBindings.CanUseNativeSkinnedLayout(contracts[0]) || !PreviewMonoBindings.CanUseNativeSkinnedLayout(contracts[1]))
                throw new NotSupportedException("Retained skinned MONO/SPI needs its exact original-input and native matrix-read receipts.");
            var result = new PreparedRetainedSkinnedInputs(use, contracts[0], contracts[1]);
            foreach (var plan in result.Plans)
                if (!SupportContract.ValidatePlan(plan, out var reason)) throw new NotSupportedException("Retained skinned camera alias: " + reason);
            foreach (var contract in contracts)
            {
                foreach (var bank in contract.Buffers)
                {
                    if (bank.Name == "UnityPerDraw" || contract.RetainsNativeMaterialBuffer(bank.Name)
                        || result.Plans.Count(plan => plan.BindingName == bank.Name) == 1
                        || PreparedParticleTrailInputs.HasNativeStereoViewLayout(bank, use.Source)) continue;
                    if (!PreparedParticleTrailInputs.HasUnreadEyeIndexLayout(bank))
                        throw new NotSupportedException("Retained skinned array has an unowned native input bank: " + bank.Name);
                    ProveXrNativeArrayInputBanks(archive, use.Shader.Report, new[] { contract.PassIndex }, contract.MaterialPassSelection.States);
                    ProvePreparedParticleMonoEyeBankUnread(archive, use.Shader.Report, contract.MaterialPassSelection.States);
                }
                if (contract.Capture != null || contract.Tessellation != null || contract.NativeScheduling != null
                    || contract.RequiresCurrentCameraArrayDepth || contract.LegacyParticleArrayDepth || contract.CurrentBloomFog
                    || contract.RequiresNativeGlobalArrayProvider || contract.NativeReflection != null || contract.TriangleGeometryStage
                    || contract.Textures.Any(texture => texture.Name == "_CameraDepthTexture" || texture.OptionalNativeGlobal
                        || !use.Source.HasProperty(texture.Name)))
                    throw new NotSupportedException("Retained skinned array needs another camera, depth, lighting or external texture owner.");
            }
            result.ValidateLive(); return result;
        }
        private static PreparedRetainedSkinnedInputs ReadCapture(RetainedStockMaterialUse use)
        {
            if (use.Current != null || use.NativeContract != null || use.RequiresCameraDepth
                || use.Shader.PreparedShader.Role != RetainedStockCameraShaderRole.PreparedNamedCapture
                || use.CaptureSelection?.Contracts.Length != 1 || use.Source.enableInstancing)
                throw new NotSupportedException("Retained skinned capture needs its exact non-instanced prepared URP capture Material family.");
            var contract = use.CaptureSelection.Contracts[0];
            if (!PreviewMonoBindings.CanUsePreparedCaptureSkinnedSourceLayout(contract)
                || PreparedNamedCaptureReflectionProof.TryRead(contract) != null)
                throw new NotSupportedException("Retained skinned capture needs its exact native matrix/input inheritance and current-camera closure; another probe or geometry producer remains unowned.");
            var result = new PreparedRetainedSkinnedInputs(use, contract, contract, use.CaptureSelection);
            result.ValidateLive(); return result;
        }

        internal void ValidateLive()
        {
            ValidateSelection();
            foreach (string name in bufferNames)
                if (!Use.Source.GetConstantBuffer(name).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Retained skinned source acquired a native constant-buffer override: " + name);
        }
        internal void ValidateSelection()
        {
            if (!Use.Source || Use.Source.shader != Use.Shader.OriginalShader || Use.Source.enableInstancing || Use.Source.renderQueue != queue
                || !Use.Shader.OriginalShader.isSupported || !Use.Shader.PrivateShader.isSupported
                || Use.Shader.OriginalShader.maximumLOD != originalLod || Use.Shader.PrivateShader.maximumLOD != privateLod
                || Shader.globalMaximumLOD != globalLod)
                throw new NotSupportedException("Retained skinned source lost its exact Material/Shader/LOD owner.");
            foreach (string keyword in ForbiddenSourceKeywords)
                if (Use.Source.IsKeywordEnabled(keyword)) throw new NotSupportedException("Retained skinned source forces an unsupported object or stereo mode.");
            if (HasAuthoredPrimary) Use.Retained?.Validate();
            else if (!IsServiceFree) Spi.MaterialPassSelection.Validate(Use.Source);
        }
        internal void ValidateRetainedProbeIdentity(Material original, Material projection)
        {
            if (!original || original.shader != Use.Shader.OriginalShader || !projection || projection.shader != Use.Shader.PrivateShader)
                throw new NotSupportedException("Retained camera skinned source/private selection probes lost their live identities.");
        }
        internal void ValidateRetainedProbes(Material original, Material projection)
        {
            ValidateRetainedProbeIdentity(original, projection);
            var authored = RetainedCamera.Primary;
            if (original.passCount != authored.AuthoredPasses.Count || projection.passCount != 1
                || original.GetTag(authored.TagName, false, "") != authored.TagValue
                || projection.GetTag(authored.TagName, false, "") != authored.TagValue)
                throw new NotSupportedException("Retained camera skinned native probes do not select the authenticated primary/caster projection.");
        }
        internal void ValidateCopy(Material copy)
        {
            RequireCopyIdentity(copy);
            if (Capture != null) return; // Its exact per-view capture publication owns the private alias buffers.
            foreach (string name in bufferNames)
                if (!copy.GetConstantBuffer(name).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Retained skinned private Material acquired a native constant-buffer override: " + name);
        }
        internal void RequireCopyIdentity(Material copy)
        {
            if (!copy || copy.shader != Use.Shader.PrivateShader || copy.enableInstancing || copy.renderQueue != ExecutionQueue)
                throw new NotSupportedException("Retained skinned private Material lost its exact source recipe.");
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal static PreviewMonoShaderContract[] ReadRetainedSkinnedContracts(byte[] archive, RetainedStockMaterialUse use)
            => WithMaterialTree(archive, use.Shader.Report, (tree, assets, manager) =>
            {
                var report = use.Shader.Report; var prepared = use.Shader.PreparedShader;
                Require(PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness)) == prepared.SourceShaderSha256,
                    "Retained skinned source differs from its complete private projection lineage.");
                Require(prepared.StereoSelection != null && ReferenceEquals(prepared.StereoSelection.Report, report),
                    "Retained skinned source needs its exact existing typed selector receipt.");
                var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
                Require(subs.Count == 1, "Retained skinned source needs its complete sole subshader.");
                var passes = Items(subs[0], "m_Passes");
                Require(passes.Count == 1 && Number(passes[0], "m_Type") == 0 && HasNoNonModifiableTextures(tree),
                    "Retained skinned source has another unowned camera topology.");
                var pass = passes[0]; bool legacy = UsesLegacyKeywordSchema(tree);
                var native = ReadNativeRendererMaterialGroupProof(tree, assets, manager, report, new[] { 0 }, false, true);
                ValidateAuthoredMaterialStageAssociations(tree, pass, report, legacy, assets.file.Metadata.UnityVersion,
                    native.Properties, requireWholeShaderCoverage: true);
                var selection = new PreviewMaterialPassSelection(use.Source, native.Features, Array.Empty<string>(), nativeAuthoredGroups: true);
                var spi = ReadTree(tree, report, legacy, 0, selection.States, NativeMaterialGroup.TypedGlobals);
                var mono = ReadTree(tree, report, legacy, 0, selection.States, NativeMaterialGroup.TypedGlobals, captureMono: true);
                spi.NativeMaterialGlobals = mono.NativeMaterialGlobals = NativeMaterialGroup.TypedGlobals;
                foreach (var contract in new[] { spi, mono })
                    Require(IsNativeTypedGlobals(contract) && IsNativeAuthoredMaterialGroup(contract.Buffers.Single(bank => bank.Name == "$Globals"), native.Properties),
                        "Retained skinned MONO/SPI must preserve every typed native Material field and its exposed-property ownership.");
                spi.MaterialPassSelection = selection; mono.MaterialPassSelection = selection;
                var schema = ReadSerializationSchema(tree);
                var programs = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, assets.file.Metadata.UnityVersion, true, false).TargetPrograms.ToArray();
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                var monoRecords = new[] { "progVertex", "progFragment" }.ToDictionary(stage => stage, SelectedMono);
                var draw = mono.Buffers.SingleOrDefault(bank => bank.Name == "UnityPerDraw");
                if (draw?.Bytes == 176)
                    mono.NativeSkinned176ReadProof = PreviewUnconsumedVaryingProof.NativeSkinnedMono176(tree, report, 0, names,
                        monoRecords, draw, schema.EntrySize, schema.IsPlayer);
                var inputLinks = new List<object>();
                foreach (var record in monoRecords["progVertex"])
                {
                    int blob = Number(record, "m_BlobIndex"); var conversion = report.StageConversions[blob - report.OriginalProgramCount];
                    Require(!conversion.StereoInstancing && conversion.Stage == "Vertex" && conversion.OriginalProgramIndex.HasValue,
                        "Retained skinned MONO input has no exact original append association.");
                    var originals = Items(Get(pass, "progVertex"), "m_SubPrograms").Where(original =>
                        Number(original, "m_BlobIndex") == conversion.OriginalProgramIndex.Value
                        && Number(original, "m_GpuProgramType") == Number(record, "m_GpuProgramType")
                        && Number(original, "m_ShaderHardwareTier") == Number(record, "m_ShaderHardwareTier")
                        && !Keywords(original, names, legacy).Contains(SupportContract.Keyword)).ToArray();
                    Require(originals.Length != 0 && originals.Skip(1).All(original => original.WriteToByteArray(false).SequenceEqual(originals[0].WriteToByteArray(false)))
                        && Get(originals[0], "m_Channels").WriteToByteArray(false).SequenceEqual(Get(record, "m_Channels").WriteToByteArray(false)),
                        "Retained skinned MONO changed its complete original native channel map.");
                    var before = ShaderMetadataAccess.ParseProgram(programs[conversion.OriginalProgramIndex.Value]).Dxbc;
                    var after = ShaderMetadataAccess.ParseProgram(programs[blob]).Dxbc;
                    Require(before.SequenceEqual(after) && Core.D3D11ProgramValidator.Validate(after).Success
                        && PreviewCameraCaptureArtifact.Hash(before) == conversion.OriginalProgramSha256
                        && PreviewCameraCaptureArtifact.Hash(after) == conversion.OutputProgramSha256,
                        "Retained skinned MONO requires its authenticated unchanged original vertex executable.");
                    inputLinks.Add(new { OriginalBlobIndex = conversion.OriginalProgramIndex.Value, SelectedMonoBlobIndex = blob,
                        DxbcSha256 = conversion.OutputProgramSha256, OriginalNativeInputsUnchanged = true });
                }
                mono.NativeVertexInputInheritance = new PreviewNativeVertexInputProof(mono, inputLinks.ToArray(), assets.file.Metadata.UnityVersion, prepared.SourceShaderSha256);
                return new[] { spi, mono };

                AssetTypeValueField[] SelectedMono(string stage)
                {
                    var records = Items(Get(pass, stage), "m_SubPrograms").Where(record =>
                        Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                        && !Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON")
                        && !Keywords(record, names, legacy).Any(IsObjectInstancingSelector)).ToArray();
                    var domain = new HashSet<string>(records.SelectMany(record => Keywords(record, names, legacy)), StringComparer.Ordinal);
                    records = records.Where(record => selection.States.All(state => !domain.Contains(state.Key)
                        || Keywords(record, names, legacy).Contains(state.Key) == state.Value)).ToArray();
                    Require(records.Length > 0 && records.Length <= 2048, "Retained skinned MONO has no bounded complete selected stage cohort.");
                    return records;
                }
            });
    }
}
