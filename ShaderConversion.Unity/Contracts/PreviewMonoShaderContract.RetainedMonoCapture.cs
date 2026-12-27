using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal PreparedMonoCaptureContractRecipe PreparedMonoCaptureRecipe;
        internal PreparedMonoCameraRoleBinding PreparedMonoCaptureRole;
        internal IReadOnlyDictionary<string, bool> PreparedMonoCaptureFeatureStates;

        internal static PreparedMonoCaptureContractRecipe PrepareRetainedMonoCapture(PreparedMonoCameraArtifact artifact, PreparationArchive archive,
            CancellationToken token = default)
        {
            if (artifact == null) throw new ArgumentNullException(nameof(artifact));
            if (!(artifact.SourceRole is PreparedNamedCaptureShader head) || artifact.Proof.RetainedCapture == null)
                throw new NotSupportedException("A retained-MONO capture recipe requires its exact prepared named-capture artifact.");
            token.ThrowIfCancellationRequested();
            return WithMaterialTree(archive, artifact.Report, (source, assets, manager) =>
            {
                artifact.Proof.RetainedCapture.ValidateSource(source, artifact.Report);
                var info = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(row => row.PathId == artifact.MonoShaderPathId);
                var target = manager.GetBaseField(assets, info);
                if (assets.file.Header.Endianness || PreviewCameraCaptureArtifact.Hash(target.WriteToByteArray(false)) != artifact.Proof.MonoShaderSha256
                    || !ReferenceEquals(head.OriginalSpiCamera, artifact.Proof.RetainedCapture.HeadCameraProof)
                    || head.PrivateShaderSha256 != artifact.Proof.ExecutionShaderSha256)
                    throw new NotSupportedException("A retained-MONO capture recipe lost its exact source/head/private Shader projection.");
                return new PreparedMonoCaptureContractRecipe(artifact, head, source, target, assets, manager, token);
            });
        }

        // A cached cold schema and ABI recipe. Bind adds only exact Material/context
        // identity; a future publication owner must separately admit native submission.
        internal sealed class PreparedMonoCaptureContractRecipe
        {
            private sealed class Cohort
            {
                internal IReadOnlyDictionary<string, bool> States;
                internal Buffer[] Buffers;
                internal TextureInput[] Textures;
                internal int[] Channels, VertexPrograms, PixelPrograms;
                internal string[] RequiredKeywords, Deferred, StateProperties;
                internal IReadOnlyDictionary<int, PreviewVertexInputLivenessProof.Evidence> Unconsumed;
                internal IReadOnlyDictionary<string, TextureInput> TextureDefaults;
                internal PreviewNativeVertexInputProof VertexProof;
            }
            internal readonly PreparedMonoCameraArtifact Artifact;
            internal readonly PreparedNamedCaptureShader HeadShader;
            internal PreparedMonoCaptureSource Source => Artifact.Proof.RetainedCapture;
            private readonly Cohort[] cohorts;
            private readonly string[] features;
            private readonly long[] owners;
            private readonly IReadOnlyDictionary<string, int> propertyTypes;
            private readonly PreviewSourcePass[][] nativePasses;
            private readonly PreviewCameraCapturePlan capture;
            private readonly string fallback, sourceMode;

            internal PreparedMonoCaptureContractRecipe(PreparedMonoCameraArtifact artifact, PreparedNamedCaptureShader head,
                AssetTypeValueField original, AssetTypeValueField target, AssetsFileInstance assets, AssetsManager manager, CancellationToken token)
            {
                Artifact = artifact; HeadShader = head; sourceMode = head.SourceLightMode;
                var form = Get(target, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
                Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 1, "Retained-MONO capture requires its sole private continuation.");
                var pass = Items(subs[0], "m_Passes").Single();
                var names = Items(pass, "m_NameIndices").ToDictionary(row => (long)Number(row, "second"), row => Get(row, "first").AsString);
                bool legacy = UsesLegacyKeywordSchema(target);
                var domain = ReadMaterialFeatureCohorts(pass, legacy, captureMono: true); features = domain.Features;
                Require(!domain.RetainsInstancing, "Retained-MONO capture has an object-instancing selector.");
                propertyTypes = new ReadOnlyDictionary<string, int>(ReadNativeMaterialPropertyTypes(Get(original, "m_ParsedForm"))
                    .ToDictionary(row => row.Key, row => row.Value, StringComparer.Ordinal));
                fallback = Get(form, "m_FallbackName").AsString; nativePasses = ReadNativePassLayouts(target);
                var bridge = Source.TextureBridge;
                Require(bridge != null && bridge.TextureName == Source.TextureName && bridge.MonoDimension == 2
                    && PreviewCameraCaptureArtifact.Hash(Items(Get(form, "m_PropInfo"), "m_Props")[bridge.PropertyIndex].WriteToByteArray(false)) == bridge.MonoPropertySha256,
                    "Retained-MONO capture lacks its exact private Texture2D bridge projection.");
                capture = new PreviewCameraCapturePlan(Source.TextureName, true, Source.SourceCapturePassIndex, Source.SourceOrdinaryPassIndex,
                    Source.ExecutionPassIndex, Source.HeadCameraProof.CapturePassSha256, Source.HeadCameraProof.OrdinaryPassSha256, 2)
                    { RequiresSingleViewCamera = true };
                var sourcePass = Items(Items(Get(original, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes")[Source.SourceOrdinaryPassIndex];
                var sourcePrograms = ShaderMetadataAccess.ReadLayout(original, legacy ? 8 : 12, assets.file.Metadata.UnityVersion, true, false,
                    failureContext: "Retained-MONO capture source program storage: ").TargetPrograms.ToArray();
                var privatePrograms = ShaderMetadataAccess.ReadLayout(target, legacy ? 8 : 12, assets.file.Metadata.UnityVersion, true, false,
                    failureContext: "Retained-MONO capture private program storage: ").TargetPrograms.ToArray();
                cohorts = domain.States.Select(states =>
                {
                    token.ThrowIfCancellationRequested();
                    var selected = new Dictionary<string, AssetTypeValueField[]>(StringComparer.Ordinal);
                    var occurrences = new List<PreparedMonoCaptureOccurrence>();
                    foreach (string stage in new[] { "progVertex", "progFragment" })
                    {
                        int kind = stage == "progVertex" ? 1 : 0;
                        var all = Source.Occurrences.Where(row => row.Stage == kind).ToArray();
                        var stageDomain = new HashSet<string>(all.SelectMany(row => row.RequiredGlobalKeywords.Concat(row.RequiredLocalKeywords)), StringComparer.Ordinal);
                        var rows = all.Where(row => states.All(state => !stageDomain.Contains(state.Key)
                            || row.RequiredGlobalKeywords.Concat(row.RequiredLocalKeywords).Contains(state.Key) == state.Value)).ToArray();
                        Require(rows.Length != 0, "Retained-MONO capture feature state has no complete stage.");
                        var stored = Items(Get(pass, stage), "m_SubPrograms");
                        foreach (var row in rows)
                        {
                            token.ThrowIfCancellationRequested();
                            Require(row.ExecutionRecordIndex >= 0 && row.ExecutionRecordIndex < stored.Count
                                && Number(stored[row.ExecutionRecordIndex], "m_BlobIndex") == row.ProgramIndex
                                && PreviewCameraCaptureArtifact.Hash(stored[row.ExecutionRecordIndex].WriteToByteArray(false)) == row.PrivateRecordSha256,
                                "Retained-MONO capture lost its exact private metadata occurrence.");
                        }
                        selected.Add(stage, rows.Select(row => stored[row.ExecutionRecordIndex]).ToArray()); occurrences.AddRange(rows);
                    }
                    var vertices = occurrences.Where(row => row.Stage == 1).ToArray(); var pixels = occurrences.Where(row => row.Stage == 0).ToArray();
                    foreach (var vertex in vertices)
                        foreach (var pixel in pixels.Where(row => row.Tier == vertex.Tier
                            && row.GpuProgramType % 2 == vertex.GpuProgramType % 2)) Source.ValidateSelection(new[] { vertex.ProgramIndex, pixel.ProgramIndex });
                    var cohort = ReadCohort(target, pass, names, legacy, states, selected, occurrences, token);
                    var prototype = CreateContract(cohort);
                    var links = new List<object>(); var channels = new HashSet<int>();
                    foreach (var vertex in vertices)
                    {
                        token.ThrowIfCancellationRequested();
                        var retained = Items(Get(sourcePass, "progVertex"), "m_SubPrograms")[vertex.SourceRecordIndex];
                        var added = Items(Get(pass, "progVertex"), "m_SubPrograms")[vertex.ExecutionRecordIndex];
                        Require(PreviewCameraCaptureArtifact.Hash(retained.WriteToByteArray(false)) == vertex.SourceRecordSha256
                            && Number(retained, "m_BlobIndex") == vertex.OriginalProgramIndex
                            && Convert.ToInt64(Get(retained, "m_ShaderRequirements").AsObject) == vertex.SourceShaderRequirements
                            && Convert.ToInt64(Get(added, "m_ShaderRequirements").AsObject) == vertex.SourceShaderRequirements,
                            "Retained-MONO capture source requirements or original occurrence changed.");
                        channels.UnionWith(NativeVertexInputAbi.ReadChannelMap(retained, added, vertex.SourceValidation,
                            NativeVertexInputAbi.UsesLegacyChannels(assets.file.Metadata.UnityVersion)));
                        var a = ShaderMetadataAccess.ParseProgram(sourcePrograms[vertex.OriginalProgramIndex]).Dxbc;
                        var b = ShaderMetadataAccess.ParseProgram(privatePrograms[vertex.ProgramIndex]).Dxbc;
                        links.Add(new Dictionary<string, object> { ["OriginalMonoProgramIndex"] = vertex.OriginalProgramIndex,
                            ["PrivateMonoProgramIndex"] = vertex.ProgramIndex, ["VertexInputAbi"] = NativeVertexInputAbi.ProveRetainedMono(a, b, vertex) });
                    }
                    Require(channels.SetEquals(cohort.Channels), "Retained-MONO vertex ABI omits a declared source channel.");
                    cohort.VertexProof = new PreviewNativeVertexInputProof(prototype, links.ToArray(), assets.file.Metadata.UnityVersion, artifact.Proof.MonoShaderSha256);
                    return cohort;
                }).ToArray();
                var prototypes = cohorts.Select(CreateContract).ToArray();
                RecordOriginallyUnexposedCaptureInputs(capture, original, prototypes, assets, manager);
                owners = prototypes[0].StoredMaterialOwners;
                Require(owners.Length != 0 && capture.OriginallyUnexposedInputs.Contains(Source.TextureName)
                    && capture.StoredUnexposedInputs.Contains(Source.TextureName), "Retained-MONO capture lacks exact original/stored input absence.");
                foreach (var requirement in Source.Occurrences.SelectMany(row => row.CaptureTexelSizeRequirements))
                    Require(capture.StoredUnexposedInputs.Contains(requirement.Parameter.Semantic), "Retained-MONO capture texel size has a stored authored override.");
            }

            private Cohort ReadCohort(AssetTypeValueField tree, AssetTypeValueField pass, Dictionary<long, string> names, bool legacy,
                IReadOnlyDictionary<string, bool> states, Dictionary<string, AssetTypeValueField[]> selected,
                List<PreparedMonoCaptureOccurrence> occurrences, CancellationToken token)
            {
                var buffers = new Dictionary<string, Buffer>(StringComparer.Ordinal); var textures = new Dictionary<string, TextureInput>(StringComparer.Ordinal);
                var channels = new HashSet<int>(); HashSet<string> required = null;
                foreach (var record in selected.Values.SelectMany(rows => rows))
                {
                    token.ThrowIfCancellationRequested(); var keys = new HashSet<string>(Keywords(record, names, legacy), StringComparer.Ordinal);
                    if (required == null) required = keys; else required.IntersectWith(keys);
                    foreach (var group in Items(record, "m_ConstantBuffers"))
                    {
                        string name = Name(group, names); int bytes = Number(group, "m_Size");
                        var fields = Items(group, "m_VectorParams").Select(field => ReadField(field, names, false, name, bytes, true, NativeMaterialGroup.TypedGlobals))
                            .Concat(Items(group, "m_MatrixParams").Select(field => ReadField(field, names, true, name, bytes, true, NativeMaterialGroup.TypedGlobals))).ToArray();
                        if (!buffers.TryGetValue(name, out var existing)) buffers.Add(name, existing = new Buffer { Name = name, Bytes = bytes,
                            Fields = fields, RequiredKeywords = new HashSet<string>(keys, StringComparer.Ordinal) });
                        else
                        {
                            existing.MergedDeclaredExtents |= existing.Bytes != bytes; existing.Bytes = Math.Max(existing.Bytes, bytes);
                            existing.RequiredKeywords.IntersectWith(keys);
                            existing.Fields = existing.Fields.Concat(fields).GroupBy(field => field.Name, StringComparer.Ordinal).Select(grouped =>
                            { Require(grouped.All(field => field.Key == grouped.First().Key && field.ArraySize == grouped.First().ArraySize), "Retained-MONO buffer fields disagree."); return grouped.First(); }).ToArray();
                        }
                        var ordered = existing.Fields.OrderBy(field => field.Offset).ToArray();
                        for (int index = 1; index < ordered.Length; index++) Require(!FieldRangesOverlap(ordered[index - 1], ordered[index]), "Retained-MONO buffer fields overlap.");
                    }
                    foreach (var texture in Items(record, "m_TextureParams"))
                    {
                        string name = Name(texture, names); int dimension = Number(texture, "m_Dim");
                        if (textures.TryGetValue(name, out var prior)) { Require(prior.Dimension == dimension, "Retained-MONO textures disagree."); prior.RequiredKeywords.IntersectWith(keys); }
                        else textures.Add(name, new TextureInput { Name = name, Dimension = dimension, RequiredKeywords = new HashSet<string>(keys, StringComparer.Ordinal) });
                    }
                }
                foreach (var record in selected["progVertex"])
                    foreach (var channel in Items(Get(record, "m_Channels"), "m_Channels")) channels.Add(Number(channel, "source"));
                var cohort = new Cohort { States = new ReadOnlyDictionary<string, bool>(states.ToDictionary(row => row.Key, row => row.Value, StringComparer.Ordinal)),
                    Buffers = buffers.Values.ToArray(), Textures = textures.Values.ToArray(), Channels = channels.OrderBy(value => value).ToArray(),
                    VertexPrograms = occurrences.Where(row => row.Stage == 1).Select(row => row.ProgramIndex).ToArray(),
                    PixelPrograms = occurrences.Where(row => row.Stage == 0).Select(row => row.ProgramIndex).ToArray(),
                    RequiredKeywords = required.Where(key => key != SupportContract.Keyword && key != "STEREO_INSTANCING_ON").OrderBy(key => key, StringComparer.Ordinal).ToArray(),
                    Deferred = Source.Report.RuntimeRequirements.Select(row => row.Kind + ": " + row.BindingName).Concat(new[] {
                        "Retained authored MONO continuation: current mono image/camera/time, exact source Material/mesh, native selection, dispatch and lifetime require separate owners." }).ToArray(),
                    StateProperties = NamedStateProperties(Get(pass, "m_State")).Distinct(StringComparer.Ordinal).ToArray(),
                    Unconsumed = PreviewVertexInputLivenessProof.Read(tree, legacy, names, selected) };
                var prototype = CreateContract(cohort);
                cohort.TextureDefaults = ReadMaterialTextureDefaults(tree, new[] { prototype }, includeConsumedTextures: true);
                foreach (var input in cohort.Textures)
                    if (cohort.TextureDefaults.TryGetValue(input.Name, out var declaration))
                    {
                        input.SerializedPropertyType = declaration.SerializedPropertyType;
                        input.SerializedDefaultDimension = declaration.SerializedDefaultDimension;
                        input.SerializedDefaultName = declaration.SerializedDefaultName;
                    }
                Require(IsNativeTypedGlobals(prototype) && PreviewMonoBindings.NativeStaticPrefix(prototype), "Retained-MONO capture requires exact typed Globals and the existing native per-draw prefix.");
                return cohort;
            }

            private PreviewMonoShaderContract CreateContract(Cohort cohort)
                => new PreviewMonoShaderContract { Report = Artifact.Report, PassIndex = Source.ExecutionPassIndex, PrimaryPassCount = 1,
                    LightMode = sourceMode, AuthoredFallback = fallback, Buffers = cohort.Buffers, Textures = cohort.Textures, Channels = cohort.Channels,
                    RequiredViewerKeywords = cohort.RequiredKeywords, SerializedPassTypes = new[] { 0 }, AuthoredSubshaderPassCounts = new[] { 1 },
                    NativePassLayouts = nativePasses, HasNonInstancedViewer = true, NativeRendererPropertyBlocks = true,
                    NativeMaterialGlobals = NativeMaterialGroup.TypedGlobals, RetainedNativePropertyTypes = propertyTypes,
                    Capture = new PreviewCameraCapturePlan(capture.TextureName, capture.Named, capture.SourceCapturePass, capture.SourceOrdinaryPass,
                        capture.DerivativeOrdinaryPass, capture.CapturePassSha256, capture.OrdinaryPassSha256, 2) { RequiresSingleViewCamera = true,
                        OriginallyUnexposedInputs = capture.OriginallyUnexposedInputs, OriginallyUnexposedTextureDimensions = capture.OriginallyUnexposedTextureDimensions,
                        StoredUnexposedInputs = capture.StoredUnexposedInputs },
                    CaptureVertexPrograms = cohort.VertexPrograms, CapturePixelPrograms = cohort.PixelPrograms, UnconsumedVertexInputs = cohort.Unconsumed,
                    MaterialTextureDefaults = cohort.TextureDefaults, StoredMaterialOwners = owners, DeferredRequirements = cohort.Deferred, StateProperties = cohort.StateProperties,
                    PreparedMonoCaptureRecipe = this, PreparedMonoCaptureFeatureStates = cohort.States,
                    NativeRendererCaptureTextureDimensions = new ReadOnlyDictionary<string, int>(new Dictionary<string, int>(StringComparer.Ordinal) { [Source.TextureName] = 2 }),
                    SubshaderIdentity = Artifact.SubshaderIdentity, NativeVertexInputInheritance = cohort.VertexProof };

            internal PreviewMonoShaderContract Bind(PreviewMonoShaderContract head, PreparedMonoCameraRoleBinding role)
            {
                if (head == null || role?.Owner == null || !role.Camera || !ReferenceEquals(role.Artifact, Artifact)
                    || role.HeadRole == null || role.HeadRole.Contracts.Length != 1 || !ReferenceEquals(role.HeadRole.Contracts[0], head)
                    || role.HeadRole.Source != role.Owner.Source || !ReferenceEquals(head.Report, Artifact.Report)
                    || head.PreparedNamedCaptureMaterial == null || !ReferenceEquals(head.PreparedNamedCaptureMaterial.Prepared.Shader, HeadShader)
                    || head.MaterialPassSelection == null || head.Capture == null || head.PassIndex != 0 || head.PrimaryPassCount != 1
                    || head.Capture.SourceCapturePass != Source.SourceCapturePassIndex || head.Capture.SourceOrdinaryPass != Source.SourceOrdinaryPassIndex
                    || head.Capture.DerivativeOrdinaryPass != Source.ExecutionPassIndex || head.Capture.TextureName != Source.TextureName
                    || head.Capture.TextureDimension != HeadShader.Capture.TextureDimension || !HasNullableStaticCaptureGroups(head))
                    throw new NotSupportedException("Retained-MONO capture binding requires its exact admitted head/source/mono context.");
                var source = role.Owner.Source; var loaded = head.PreparedNamedCaptureMaterial;
                loaded.ValidateSourceMaterial(head, source); head.PreparedNamedCaptureSlot?.ValidateSource(); head.PreparedCaptureOrdinaryDispatch?.Validate(head);
                role.Owner.Shader.Validate(); head.MaterialPassSelection.Validate(source);
                Require(head.NativeMaterialOwner(source) == loaded.Prepared.MaterialPathId && owners.Contains(loaded.Prepared.MaterialPathId)
                    && features.All(feature => head.MaterialPassSelection.States.ContainsKey(feature)), "Retained-MONO capture source selection or stored owner differs.");
                var selected = cohorts.Where(cohort => cohort.States.All(state => head.MaterialPassSelection.States[state.Key] == state.Value)).ToArray();
                Require(selected.Length == 1, "Retained-MONO capture source features do not resolve one exact cached cohort.");
                var result = CreateContract(selected[0]);
                result.MaterialPassSelection = head.MaterialPassSelection; result.PreparedMonoCaptureRole = role;
                result.PreparedNamedCaptureMaterial = loaded; result.PreparedNamedCaptureColorCopy = head.PreparedNamedCaptureColorCopy;
                result.NativeMaterialColorCopy = head.PreparedNamedCaptureColorCopy?.ColorCopy;
                result.SubshaderIdentityShader = role.MonoShader;
                Func<long, UnityEngine.Object> getter = id => loaded.Bundle.Get(loaded.Prepared.MaterialMemberId, id);
                var original = loaded.Source;
                Require(getter(loaded.Prepared.MaterialPathId) == original && original.shader == role.Owner.Shader.OriginalShader,
                    "Retained-MONO capture lost its same-member original Material getter.");
                var materialOwners = new Dictionary<Material, long> { [original] = loaded.Prepared.MaterialPathId };
                if (source != original) materialOwners.Add(source, loaded.Prepared.MaterialPathId);
                result.nativeMaterialOwners = materialOwners;
                if (result.NativeMaterialColorCopy != null)
                    result.legacyDepthMaterialColorCopies = new Dictionary<Material, PreviewMaterialColorCopy> { [source] = result.NativeMaterialColorCopy };
                result.StoredNativeMaterialOwner = new PreviewStoredNativeMaterialOwner(original, original.shader, getter,
                    new PreviewStoredNativeMaterialFields(loaded.Prepared.MaterialPathId, Source.Occurrences.SelectMany(row => row.MaterialNativeGroups)
                        .SelectMany(bank => bank.Members).Where(member => member.IsMaterialProperty).Select(member => member.Parameter.Semantic)));
                foreach (var bank in Artifact.Proof.Banks)
                    if (loaded.HasSourceBufferOverride(result, bank.SourceBufferName))
                        throw new NotSupportedException("Retained-MONO current camera inputs cannot replace a source buffer override.");
                Require(result.NativeVertexInputInheritance.Matches(result), "Retained-MONO capture cached ABI differs from its bound source feature snapshot.");
                ValidateBoundSource(result);
                return result;
            }

            // Reusable live identity/selector/override boundary. The publication owner
            // decides when its validation policy requires this check; no frame audit is installed.
            internal void ValidateBoundSource(PreviewMonoShaderContract contract)
            {
                var role = contract?.PreparedMonoCaptureRole;
                if (contract == null || !ReferenceEquals(contract.PreparedMonoCaptureRecipe, this) || role?.Owner == null
                    || !ReferenceEquals(role.Artifact, Artifact) || role.HeadRole.Contracts.Length != 1
                    || !ReferenceEquals(contract.MaterialPassSelection, role.HeadRole.Contracts[0].MaterialPassSelection)
                    || !ReferenceEquals(contract.PreparedNamedCaptureMaterial, role.HeadRole.Contracts[0].PreparedNamedCaptureMaterial)
                    || contract.Capture == null || !contract.Capture.RequiresSingleViewCamera || contract.Capture.TextureDimension != 2
                    || contract.MaterialPassSelection.Source != role.Owner.Source)
                    throw new NotSupportedException("Retained-MONO capture source validation requires its exact bound contract/context.");
                var head = role.HeadRole.Contracts[0]; var loaded = contract.PreparedNamedCaptureMaterial;
                role.Owner.Shader.Validate(); loaded.ValidateSourceMaterial(head, role.Owner.Source);
                head.PreparedNamedCaptureSlot?.ValidateSource(); head.PreparedCaptureOrdinaryDispatch?.Validate(head);
                contract.MaterialPassSelection.Validate(role.Owner.Source);
                foreach (var bank in Artifact.Proof.Banks)
                    if (loaded.HasSourceBufferOverride(contract, bank.SourceBufferName))
                        throw new NotSupportedException("Retained-MONO camera source acquired a conflicting native buffer override.");
            }
        }
    }
}
