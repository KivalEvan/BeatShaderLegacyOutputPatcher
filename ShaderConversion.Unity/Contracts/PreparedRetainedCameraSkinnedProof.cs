using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using AssetsTools.NET;

namespace ShaderConversion.Unity
{
    // Cold certificate only. The original SMR retains deformation and absent inputs.
    internal sealed class PreparedRetainedCameraSkinnedProof
    {
        internal readonly OriginalAuthoredSubshaderSelectionData Primary;
        internal readonly string[] BufferNames;
        internal readonly int CohortCount;
        internal PreparedRetainedCameraSkinnedProof(OriginalAuthoredSubshaderSelectionData primary, IReadOnlyList<PreviewMonoShaderContract> contracts)
        {
            Primary = primary; CohortCount = contracts.Count;
            BufferNames = contracts.SelectMany(contract => contract.Buffers).Select(bank => bank.Name)
                .Distinct(StringComparer.Ordinal).ToArray();
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        // Metadata cohorts certify every retained camera variant without inventing a
        // live Material selection or freezing another camera's global feature state.
        internal IReadOnlyDictionary<string, bool> RetainedCameraSkinnedFeatureStates { get; private set; }

        internal static PreparedRetainedCameraSkinnedProof ReadRetainedCameraSkinnedProof(byte[] archive, RetainedStockMaterialUse use)
            => WithMaterialTree(archive, use.Shader.Report, (tree, assets, manager) =>
            {
                var report = use.Shader.Report; var prepared = use.Shader.PreparedShader; var role = prepared.RetainedRole;
                var primary = role?.AuthoredSelection ?? prepared.StructuralPrimary;
                Require(primary != null && ReferenceEquals(prepared.Report, report)
                    && report.StructuralStageOccurrences?.FormatVersion == 1
                    && PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness)) == prepared.SourceShaderSha256,
                    "Retained camera skinned inputs lost their complete source/Material/role association.");
                if (role != null)
                {
                    Require(use.Retained != null && ReferenceEquals(role.Report, report)
                        && ReferenceEquals(use.Retained.Owner.Owner.Artifact.Proof.Report, report)
                        && role.SourceShaderSha256 == use.Retained.Owner.Owner.Artifact.Proof.SourceShaderSha256,
                        "Retained camera skinned inputs lost their complete source/Material/role association.");
                    var replay = RetainedCameraRoleProof.Create(tree, report, assets.file.Metadata.UnityVersion);
                    Require(replay.SourceShaderSha256 == role.SourceShaderSha256 && replay.PrivateShaderSha256 == role.PrivateShaderSha256
                        && replay.CameraBufferPlans.SequenceEqual(prepared.CameraBufferPlans),
                        "Retained camera skinned inputs need the full primary/caster structural replay.");
                }
                // The sole-pass projection already authenticated the full structural replay.
                // Its source and pass hashes bind the cohorts below to that exact snapshot.
                else Require(use.Retained == null && prepared.Role == RetainedStockCameraShaderRole.OrdinaryCamera
                    && primary.AuthoredPasses.Count == 1, "Skinned primary has another scheduling owner.");
                var passes = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
                var pass = passes[0]; bool legacy = UsesLegacyKeywordSchema(tree);
                RequireProfile(HasNoNonModifiableTextures(tree), "Retained camera skinned inputs have unowned non-modifiable textures.");
                Require(PreviewCameraCaptureArtifact.Hash(pass.WriteToByteArray(assets.file.Header.Endianness)) == prepared.RetainedCameraPassSha256,
                    "Retained camera skinned inputs changed the complete primary pass.");
                var native = ReadNativeRendererMaterialGroupProof(tree, assets, manager, report, new[] { 0 }, false, true);
                ValidateAuthoredMaterialStageAssociations(tree, pass, report, legacy, assets.file.Metadata.UnityVersion,
                    native.Properties, requireWholeShaderCoverage: role == null);
                foreach (var plan in prepared.CameraBufferPlans)
                    RequireProfile(SupportContract.ValidatePlan(plan, out var reason), "Retained camera skinned alias: " + reason);

                var schema = ReadSerializationSchema(tree);
                var programs = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, assets.file.Metadata.UnityVersion, true, false).TargetPrograms.ToArray();
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                var covered = new HashSet<Tuple<string, int>>();
                var contracts = new List<PreviewMonoShaderContract>();
                foreach (bool mono in new[] { false, true })
                foreach (var states in ReadMaterialFeatureCohorts(pass, legacy, captureMono: mono).States)
                {
                    var contract = ReadTree(tree, report, legacy, 0, states, NativeMaterialGroup.TypedGlobals, captureMono: mono);
                    contract.NativeMaterialGlobals = NativeMaterialGroup.TypedGlobals;
                    contract.RetainedCameraSkinnedFeatureStates = new ReadOnlyDictionary<string, bool>(
                        states.ToDictionary(state => state.Key, state => state.Value, StringComparer.Ordinal));
                    RequireProfile(IsNativeTypedGlobals(contract)
                        && IsNativeAuthoredMaterialGroup(contract.Buffers.Single(bank => bank.Name == "$Globals"), native.Properties),
                        "Retained camera skinned inputs need complete exposed native Material fields in every MONO/SPI cohort.");
                    var selected = new[] { "progVertex", "progFragment" }.ToDictionary(stage => stage, Selected);
                    var draw = contract.Buffers.SingleOrDefault(bank => bank.Name == "UnityPerDraw");
                    if (draw?.Bytes == 176)
                        contract.NativeSkinned176ReadProof = mono
                            ? PreviewUnconsumedVaryingProof.NativeSkinnedMono176(tree, report, 0, names, selected, draw, schema.EntrySize, schema.IsPlayer)
                            : PreviewUnconsumedVaryingProof.NativeSkinned176(tree, report, 0, names, selected, draw, schema.EntrySize, schema.IsPlayer);
                    contract.NativeVertexInputInheritance = mono ? MonoInputs(contract, selected["progVertex"])
                        : ReadNativeVertexInputProof(archive, tree, assets, contract, CancellationToken.None);
                    RequireProfile(contract.NativeVertexInputInheritance.Matches(contract) && PreviewMonoBindings.CanUseNativeSkinnedLayout(contract),
                        "Retained camera skinned MONO/SPI needs its exact original native channel and matrix-read certificate.");
                    ValidateInputs(contract, states);
                    contracts.Add(contract);

                    AssetTypeValueField[] Selected(string stage)
                    {
                        var records = Items(Get(pass, stage), "m_SubPrograms");
                        var candidates = records.Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                            && Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON") != mono
                            && !Keywords(record, names, legacy).Any(IsObjectInstancingSelector)).ToArray();
                        var domain = new HashSet<string>(candidates.SelectMany(record => Keywords(record, names, legacy)), StringComparer.Ordinal);
                        var result = candidates.Where(record => states.All(state => !domain.Contains(state.Key)
                            || Keywords(record, names, legacy).Contains(state.Key) == state.Value)).ToArray();
                        Require(result.Length > 0 && result.Length <= 2048, "Retained camera skinned inputs lost a bounded complete stage cohort.");
                        foreach (var record in result) covered.Add(Tuple.Create(stage, records.FindIndex(candidate => ReferenceEquals(candidate, record))));
                        return result;
                    }
                }
                var expected = new HashSet<Tuple<string, int>>(report.StructuralStageOccurrences.Stages
                    .Where(occurrence => occurrence.SubShaderIndex == 0 && occurrence.PassIndex == 0)
                    .Select(occurrence => Tuple.Create(occurrence.Stage == "Vertex" ? "progVertex" : "progFragment", occurrence.AddedRecordIndex)));
                Require(covered.SetEquals(expected), "Retained camera skinned certificates do not cover every primary structural stage occurrence.");
                return new PreparedRetainedCameraSkinnedProof(primary, contracts);

                PreviewNativeVertexInputProof MonoInputs(PreviewMonoShaderContract contract, AssetTypeValueField[] records)
                {
                    var links = new List<object>();
                    foreach (var record in records)
                    {
                        int blob = Number(record, "m_BlobIndex"), added = blob - report.OriginalProgramCount;
                        Require(added >= 0 && added < report.StageConversions.Count, "Retained camera skinned MONO lost its appended vertex association.");
                        var conversion = report.StageConversions[added];
                        Require(conversion.Stage == "Vertex" && !conversion.StereoInstancing && conversion.OriginalProgramIndex.HasValue,
                            "Retained camera skinned MONO needs its exact original vertex executable.");
                        var originals = Items(Get(pass, "progVertex"), "m_SubPrograms").Where(original =>
                            Number(original, "m_BlobIndex") == conversion.OriginalProgramIndex.Value
                            && Number(original, "m_GpuProgramType") == Number(record, "m_GpuProgramType")
                            && Number(original, "m_ShaderHardwareTier") == Number(record, "m_ShaderHardwareTier")
                            && !Keywords(original, names, legacy).Contains(SupportContract.Keyword)).ToArray();
                        Require(originals.Length != 0 && originals.Skip(1).All(original => original.WriteToByteArray(false).SequenceEqual(originals[0].WriteToByteArray(false)))
                            && Get(originals[0], "m_Channels").WriteToByteArray(false).SequenceEqual(Get(record, "m_Channels").WriteToByteArray(false)),
                            "Retained camera skinned MONO changed its original native channel map.");
                        var before = ShaderMetadataAccess.ParseProgram(programs[conversion.OriginalProgramIndex.Value]).Dxbc;
                        var after = ShaderMetadataAccess.ParseProgram(programs[blob]).Dxbc;
                        Require(before.SequenceEqual(after) && Core.D3D11ProgramValidator.Validate(after).Success
                            && PreviewCameraCaptureArtifact.Hash(before) == conversion.OriginalProgramSha256 && PreviewCameraCaptureArtifact.Hash(after) == conversion.OutputProgramSha256,
                            "Retained camera skinned MONO changed its authenticated original vertex executable.");
                        links.Add(new { OriginalBlobIndex = conversion.OriginalProgramIndex.Value, SelectedMonoBlobIndex = blob,
                            DxbcSha256 = conversion.OutputProgramSha256, OriginalNativeInputsUnchanged = true });
                    }
                    return new PreviewNativeVertexInputProof(contract, links.ToArray(), assets.file.Metadata.UnityVersion, prepared.SourceShaderSha256);
                }

                void RequireProfile(bool condition, string message)
                {
                    if (!condition) throw new NotSupportedException(message);
                }

                void ValidateInputs(PreviewMonoShaderContract contract, IReadOnlyDictionary<string, bool> states)
                {
                    foreach (var bank in contract.Buffers)
                    {
                        if (bank.Name == "UnityPerDraw" || contract.RetainsNativeMaterialBuffer(bank.Name)
                            || IsNativeAuthoredMaterialGroup(bank, native.Properties)
                            || prepared.CameraBufferPlans.Count(plan => plan.BindingName == bank.Name) == 1
                            || PreparedParticleTrailInputs.HasNativeStereoViewLayout(bank, use.Source)) continue;
                        RequireProfile(PreparedParticleTrailInputs.HasUnreadEyeIndexLayout(bank),
                            "Retained camera skinned array has an unowned native input bank: " + bank.Name);
                        ProveXrNativeArrayInputBanks(archive, report, new[] { 0 }, states);
                        ProvePreparedParticleMonoEyeBankUnread(archive, report, states);
                    }
                    RequireProfile(contract.Capture == null && contract.Tessellation == null && contract.NativeScheduling == null
                        && !contract.RequiresCurrentCameraArrayDepth && !contract.LegacyParticleArrayDepth && !contract.CurrentBloomFog
                        && !contract.RequiresNativeGlobalArrayProvider && contract.NativeReflection == null && !contract.TriangleGeometryStage
                        && !contract.Textures.Any(texture => texture.Name == "_CameraDepthTexture" || texture.OptionalNativeGlobal
                            || !use.Source.HasProperty(texture.Name)),
                        "Retained camera skinned inputs need another depth, capture, lighting or external texture owner.");
                }
            });
    }
}
