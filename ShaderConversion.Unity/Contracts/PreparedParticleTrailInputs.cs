using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using UnityEngine;
using UnityEngine.Rendering;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    // Closed selected-trail inputs. The original report and excluded source roles remain intact.
    internal sealed class PreparedParticleTrailInputs
    {
        private static readonly string[] ForbiddenKeywords = { "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON", "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "STEREO_INSTANCING_ON" };
        internal readonly RetainedStockMaterialUse Use;
        internal readonly PreparedParticleColorRole Role;
        internal readonly PreviewMonoShaderContract Contract;
        internal readonly NativeUrpCameraReport NativeTrail;
        internal bool RequiresAuthoredTrailSpi => Use.NativeContract != null;
        internal readonly RuntimeBufferPlan[] Plans;
        internal readonly string[] OverrideBuffers;
        internal bool RequiresDepth => Use.Shader.PreparedShader.CurrentMonoParticleBody != null && Contract.RequiresCurrentCameraArrayDepth;
        private readonly int sourceLod, privateLod, globalLod, sourceQueue;
        private PreparedParticleTrailInputs(RetainedStockMaterialUse use, PreviewMonoShaderContract contract, PreparedParticleColorRole role)
        {
            Use = use; Contract = contract; Role = role; Plans = use.Shader.PreparedShader.CameraBufferPlans.ToArray();
            if (contract == null)
            {
                // The converted program keeps the original vertex inputs and every
                // feature selector. It needs a private list, but no camera alias.
                NativeTrail = use.Shader.Report.NativeUrpCamera;
                OverrideBuffers = NativeTrail.BufferNames;
            }
            else OverrideBuffers = contract.Buffers.Select(buffer => buffer.Name).Concat(Plans.SelectMany(plan => new[] { plan.SourceBufferName, plan.BindingName }))
                    .Distinct(StringComparer.Ordinal).ToArray();
            sourceQueue = use.Source.renderQueue;
            sourceLod = use.Shader.OriginalShader.maximumLOD; privateLod = use.Shader.PrivateShader.maximumLOD; globalLod = Shader.globalMaximumLOD;
        }
        internal static PreparedParticleTrailInputs ReadNativeTrail(RetainedStockMaterialUse use, Material original,
            long materialId, Func<long, UnityEngine.Object> getter)
        {
            if (!use.Shader.PreparedShader.IsNativeCameraCompanion || !original || getter(materialId) != original
                || original.shader != use.Shader.OriginalShader || !use.Source || use.Source.shader != original.shader
                || !PreparedNativeUrpCameraSlots.MatchesShader(original.shader) || use.Source.renderQueue <= 2500
                || use.Shader.PreparedShader.CameraBufferPlans.Count != 0)
                throw new NotSupportedException("The native trail needs its addressed transparent source and exact camera projection.");
            var inputs = new PreparedParticleTrailInputs(use, null, PreparedParticleColorRole.TrailOnly);
            inputs.ValidateLive();
            return inputs;
        }
        internal static PreparedParticleTrailInputs ReadAuthoredTrail(RetainedStockMaterialUse use, StructuralMaterialCameraArtifact artifact)
        {
            var contract = use.NativeContract;
            var shader = use.Shader.PreparedShader;
            // The selected stock projection carries SPI programs only. Retain the
            // original renderer's native stream ABI and the existing camera producer.
            if (!ReferenceEquals(shader.NativeRole?.MaterialCamera, artifact) || artifact.ExecutionPassCount != 1
                || !artifact.OwnsExecutionContract(contract) || artifact.UrpMainLightBinding != null
                || contract.NativeAuthoredCamera == null || contract.NativeVertexInputInheritance?.Matches(contract) != true
                || !PreviewNativeParticleProfiles.HasNativeDrawPrefix(contract)
                || contract.Buffers.Single(bank => bank.Name == "UnityPerDraw").Fields
                    .Any(field => field.Name != "unity_ObjectToWorld" && field.Name != "unity_WorldToObject")
                || use.Source.renderQueue <= RenderQueueRange.opaque.upperBound || use.RequiresCameraDepth
                || contract.Capture != null || contract.NativeScheduling != null || contract.NativeReflection != null
                || contract.RequiresNativeGlobalArrayProvider || contract.RequiresCurrentCameraArrayDepth || contract.LegacyParticleArrayDepth
                || contract.CurrentBloomFog || contract.Tessellation != null || contract.TriangleGeometryStage
                || contract.Textures.Any(texture => texture.Name == "_CameraDepthTexture" || texture.OptionalNativeGlobal
                    || !use.Source.HasProperty(texture.Name)))
                throw new NotSupportedException("The native-authored trail needs an unchanged vertex ABI and only its existing Material and camera inputs.");
            var plans = shader.CameraBufferPlans;
            foreach (var plan in plans)
                if (!SupportContract.ValidatePlan(plan, out var reason))
                    throw new NotSupportedException("Native-authored trail camera alias: " + reason);
            foreach (var bank in contract.Buffers)
                if (bank.Name != "UnityPerDraw" && !contract.RetainsNativeMaterialBuffer(bank.Name)
                    && plans.Count(plan => plan.SourceBufferName == bank.Name || plan.BindingName == bank.Name) != 1
                    && !HasNativeStereoViewLayout(bank, use.Source) && !HasUnreadEyeIndexLayout(bank))
                    throw new NotSupportedException("The native-authored trail has an unowned buffer: " + bank.Name);
            var result = new PreparedParticleTrailInputs(use, contract, PreparedParticleColorRole.TrailOnly);
            contract.PreparedParticleTrailInputs = result;
            result.ValidateLive();
            return result;
        }

        internal static PreparedParticleTrailInputs ReadPlayer(RetainedStockMaterialUse use, PreviewMonoShaderContract contract,
            Material original, long materialId, Func<long, UnityEngine.Object> getter)
        {
            var player = use.Shader.PreparedShader.PlayerTrailRole;
            if (use.Source.enableInstancing && !contract.HasPreparedNativeCameraStaticCapability
                || !player.OwnsQualifiedContract(contract) || !ReferenceEquals(contract.NativeCameraExecutionArtifact, player)
                || contract.NativeVertexInputInheritance?.Matches(contract) != true || use.Source.renderQueue <= 2500
                || !PreviewNativeParticleProfiles.HasNativeDrawPrefix(contract)
                || contract.Buffers.Single(b => b.Name == "UnityPerDraw").Fields.Any(f => f.Name != "unity_ObjectToWorld" && f.Name != "unity_WorldToObject")
                || contract.Textures.Any(t => t.OptionalNativeGlobal || !use.Source.HasProperty(t.Name)))
                throw new NotSupportedException("The player trail lacks its paired camera, local inputs or native vertex stream certificate.");
            var owned = contract.WithStoredNativeMaterialFieldOwner(original.shader, original, getter,
                new PreviewStoredNativeMaterialFields(materialId, Array.Empty<string>()));
            var result = new PreparedParticleTrailInputs(use, owned, PreparedParticleColorRole.TrailOnly);
            owned.PreparedParticleTrailInputs = result; result.ValidateLive(); return result;
        }

        internal static PreparedParticleTrailInputs Read(PreparedParticleShaderEvidence evidence, RetainedStockMaterialUse use, long storedMaterialId,
            Material original, Func<long, UnityEngine.Object> getter, PreviewMaterialColorCopy colorCopy = null,
            PreparedParticleColorRole role = PreparedParticleColorRole.TrailOnly)
        {
            if (use == null || getter == null || evidence == null) throw new ArgumentNullException();
            if (use.Shader.PreparedShader.CurrentMonoParticleBody is { } body)
            {
                if (role != PreparedParticleColorRole.BodyOnly || getter(storedMaterialId) != original
                    || !original || !use.Source || original.shader != use.Shader.OriginalShader || use.Source.shader != original.shader
                    || original.HasProperty(PreparedRetainedStockDepthInput.TextureName)
                    || use.Source.HasProperty(PreparedRetainedStockDepthInput.TextureName)
                    || use.Source.renderQueue <= 2500)
                    throw new NotSupportedException("Premultiplied particle body needs its exact transparent local Material without an authored depth override.");
                var selected = body.Family.ResolveNativeBillboardBodyTrail(use.Source, storedMaterialId, getter, colorCopy).Contracts.Single();
                // The family proves the complete current camera/texture layout. The
                // retained stock service binds only its authored original body slot.
                var owned = selected.WithStoredNativeMaterialFieldOwner(original.shader, original, getter,
                    new PreviewStoredNativeMaterialFields(storedMaterialId, System.Array.Empty<string>()));
                using (var inheritance = new PreviewNativeVertexInputInheritance())
                    owned = inheritance.Apply(body.SourceBytes, owned);
                var prepared = new PreparedParticleTrailInputs(use, owned, role);
                owned.PreparedParticleTrailInputs = prepared; prepared.ValidateLive(); return prepared;
            }
            if (use.CaptureOwner != null || use.NativeContract != null || use.Shader.PreparedShader.NativeRole != null
                || use.Shader.PreparedShader.StructuralPrimary != null
                || use.Shader.PreparedShader.Role != RetainedStockCameraShaderRole.OrdinaryCamera
                    && use.Shader.PreparedShader.Role != RetainedStockCameraShaderRole.RetainedCamera
                    && !(role == PreparedParticleColorRole.TrailOnly && use.Shader.PreparedShader.StaticMonoTrailRole != null))
                throw new NotSupportedException("The prepared native particle trail needs its existing ordinary or retained camera-alias proof; per-Material camera/capture owners remain held.");
            use.Validate();
            if (getter(storedMaterialId) != original || !original || original.shader != use.Shader.OriginalShader)
                throw new NotSupportedException("The prepared particle trail lost its exact addressed original Material and caller-copy association.");
            bool nativeTrail = use.Shader.PreparedShader.RequiresTrailMaterialProof;
            if (nativeTrail && (role != PreparedParticleColorRole.TrailOnly || use.Source.renderQueue <= 2500))
                throw new NotSupportedException("Retained particle inputs require a transparent trail-only slot.");
            var contract = evidence.Bind(use.Source, storedMaterialId, original, getter, nativeTrail, out var proof);
            if (use.Source != original)
            {
                if (colorCopy == null && use.Retained?.Association != null)
                    colorCopy = original.HasProperty("_Color") ? PreviewMaterialColorCopy.Borrow(original, use.Source)
                        : PreviewMaterialColorCopy.BorrowUnchanged(original, use.Source);
                if (colorCopy == null || colorCopy.Material != use.Source || colorCopy.Original != original)
                    throw new NotSupportedException("Particle trail native fields need the exact original or an admitted creation-boundary color copy.");
                contract = contract.WithNativeMaterialColorCopy(colorCopy);
            }
            contract = evidence.ApplyInheritance(contract, proof);
            if (role == PreparedParticleColorRole.BodyOnly && (!PreviewNativeParticleProfiles.CameraPass(contract)
                || contract.NativeVertexInputInheritance?.Matches(contract) != true))
                throw new NotSupportedException("Prepared particle body needs its exact native camera-pass and unchanged source vertex-input certificate.");
            if (!PreviewNativeParticleProfiles.HasNativeDrawPrefix(contract)
                || contract.Buffers.Single(buffer => buffer.Name == "UnityPerDraw").Fields
                    .Any(field => field.Name != "unity_ObjectToWorld" && field.Name != "unity_WorldToObject"))
                throw new NotSupportedException("Prepared particle trail keeps its complete matrix-only engine draw prefix; no object words are supplied.");
            var plans = use.Shader.PreparedShader.CameraBufferPlans;
            foreach (var plan in plans)
                if (!SupportContract.ValidatePlan(plan, out var reason)) throw new NotSupportedException("Prepared particle camera alias: " + reason);
            foreach (var bank in contract.Buffers)
            {
                if (bank.Name == "UnityPerDraw" || contract.RetainsNativeMaterialBuffer(bank.Name)
                    || plans.Count(plan => plan.BindingName == bank.Name) == 1 || HasNativeStereoViewLayout(bank, use.Source)
                    || use.Shader.PreparedShader.StaticMonoTrailRole != null && plans.Count(plan => plan.SourceBufferName == bank.Name) == 1) continue;
                if (!HasUnreadEyeIndexLayout(bank))
                    throw new NotSupportedException("Prepared particle trail has an unowned non-Material bank: " + bank.Name);
                try
                {
                    evidence.ProveUnreadEyeBank(proof);
                }
                catch (System.IO.InvalidDataException failure)
                { throw new NotSupportedException("Prepared particle singleton eye bank needs its exact selected SPI and compatibility MONO unread proof.", failure); }
            }
            if (contract.Capture != null || contract.Tessellation != null || contract.NativeScheduling != null
                || contract.RequiresCurrentCameraArrayDepth || contract.LegacyParticleArrayDepth || contract.CurrentBloomFog
                || contract.RequiresNativeGlobalArrayProvider || contract.NativeReflection != null || contract.TriangleGeometryStage
                || contract.Textures.Any(texture => texture.Name == "_CameraDepthTexture" || texture.OptionalNativeGlobal
                    || !use.Source.HasProperty(texture.Name) && (!nativeTrail || contract.RetainedNativePropertyTypes.ContainsKey(texture.Name))))
                throw new NotSupportedException("Prepared particle trail needs another camera/depth/lighting/capture resource owner.");
            var result = new PreparedParticleTrailInputs(use, contract, role);
            contract.PreparedParticleTrailInputs = result; result.ValidateLive(); return result;
        }
        internal static bool HasNativeStereoViewLayout(PreviewMonoShaderContract.Buffer bank, Material source)
        {
            // The stock SPI RendererList inherits URP's paired-camera bank. Compatibility
            // MONO reads the existing frame alias; neither path binds a private stereo bank.
            var native = NativeSoleCameraBufferSchema.StereoPlan();
            return bank.Name == native.SourceBufferName && bank.Bytes == native.ByteSize && !bank.DeferredOriginalInstancing
                && bank.Fields.Length != 0 && !source.HasProperty(bank.Name)
                && bank.Fields.All(field => !source.HasProperty(field.Name) && native.Parameters.Any(expected =>
                    field.Name == expected.Semantic && field.Offset == expected.ByteOffset && field.Type == (int)expected.NumericType
                    && field.Components == expected.ComponentCount && field.Rows == expected.MatrixRows
                    && field.Count == expected.ArrayCount && field.ArraySize == expected.ArrayCount));
        }
        internal static bool HasUnreadEyeIndexLayout(PreviewMonoShaderContract.Buffer bank)
            => bank.Name == "UnityStereoEyeIndex" && bank.Bytes == 16 && !bank.DeferredOriginalInstancing && bank.Fields.Length == 1
                && bank.Fields.All(field => field.Name == "unity_StereoEyeIndex" && field.Offset == 0 && field.Type == 1
                    && field.Rows == 0 && field.Components == 1 && field.Count == 1 && field.ArraySize == 0 && field.UnreadByProgram);
        internal void RequireSamePrivateRecipe(PreparedParticleTrailInputs other)
        {
            var states = Contract.MaterialPassSelection.States;
            var otherStates = other.Contract.MaterialPassSelection.States;
            if (!ReferenceEquals(Use.Source, other.Use.Source) || !ReferenceEquals(Use.Shader, other.Use.Shader)
                || !ReferenceEquals(Contract.Report, other.Contract.Report) || Contract.PassIndex != other.Contract.PassIndex
                || states.Count != otherStates.Count || states.Any(state => !otherStates.TryGetValue(state.Key, out bool value) || value != state.Value)
                || !Plans.SequenceEqual(other.Plans) || !OverrideBuffers.SequenceEqual(other.OverrideBuffers))
                throw new NotSupportedException("Aliased active particle slots have different selected private Material recipes.");
        }
        internal bool Owns(PreviewMonoShaderContract contract) => ReferenceEquals(Contract, contract)
            && ReferenceEquals(contract.PreparedParticleTrailInputs, this) && ReferenceEquals(contract.Report, Use.Shader.Report);
        internal void ValidateLive()
        {
            var source = Use.Source;
            if (!source || source.shader != Use.Shader.OriginalShader
                || source.enableInstancing && Use.Shader.PreparedShader.PlayerTrailRole == null
                || Use.Shader.OriginalShader.maximumLOD != sourceLod || Use.Shader.PrivateShader.maximumLOD != privateLod
                || Shader.globalMaximumLOD != globalLod
                )
                throw new NotSupportedException("Prepared particle source lost its exact non-instanced source selection or primary LOD domain.");
            foreach (string keyword in ForbiddenKeywords)
                if (source.IsKeywordEnabled(keyword)) throw new NotSupportedException("Prepared particle source forces an unsupported object/stereo selector.");
            if (NativeTrail == null)
            {
                Contract.MaterialPassSelection.Validate(source);
                if (RequiresAuthoredTrailSpi)
                {
                    Use.ValidateLiveNativeSelection();
                    if (source.renderQueue != sourceQueue)
                        throw new NotSupportedException("The native-authored trail lost its admitted transparent queue.");
                }
                else Contract.StoredNativeMaterialOwner.Validate();
            }
            foreach (string bank in OverrideBuffers)
                if (!source.GetConstantBuffer(bank).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Prepared particle source has a Material constant-buffer override: " + bank);
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreparedParticleTrailInputs PreparedParticleTrailInputs;
        // The existing XR proof covers the selected SPI programs. Check their actual
        // compatibility MONO peers separately; no singleton eye value is supplied.
        internal static void ProvePreparedParticleMonoEyeBankUnread(byte[] source, ShaderConversionReport report,
            IReadOnlyDictionary<string, bool> states)
            => WithMaterialTree(source, report, (tree, assets, manager) =>
            {
                var pass = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[0];
                bool legacy = UsesLegacyKeywordSchema(tree);
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                var layout = ShaderMetadataAccess.ReadLayout(tree, ReadSerializationSchema(tree).EntrySize, assets.file.Metadata.UnityVersion, true, false);
                var programs = layout.TargetPrograms.ToArray();
                var vertices = Selected("progVertex"); var fragments = Selected("progFragment");
                var pixels = fragments.Select(Program).ToArray();
                foreach (var record in vertices.Concat(fragments))
                {
                    var bindings = Items(record, "m_ConstantBufferBindings").Where(binding => Name(binding, names) == "UnityStereoEyeIndex").ToArray();
                    Require(bindings.Length <= 1, "Prepared particle MONO has an ambiguous singleton-eye binding.");
                    if (bindings.Length == 0) continue;
                    int slot = Number(bindings[0], "m_Index"); bool read = false;
                    var proof = vertices.Contains(record)
                        ? Core.D3D11ProgramRetargeter.ValidateUnobservableVertexField(Program(record), pixels, slot, 0, 16, out read)
                        : Core.D3D11ProgramRetargeter.ValidateUnreadFragmentField(Program(record), slot, 0, 16);
                    if (!proof.Success || read)
                        throw new NotSupportedException("Prepared particle MONO reads or cannot prove its complete singleton eye bank unused: "
                            + string.Join("; ", proof.Diagnostics));
                }
                return true;

                AssetTypeValueField[] Selected(string stage)
                {
                    var records = Items(Get(pass, stage), "m_SubPrograms").Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                        && !Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON")
                        && !Keywords(record, names, legacy).Any(IsObjectInstancingSelector)).ToArray();
                    var domain = new HashSet<string>(records.SelectMany(record => Keywords(record, names, legacy)), StringComparer.Ordinal);
                    records = records.Where(record => states.All(state => !domain.Contains(state.Key)
                        || Keywords(record, names, legacy).Contains(state.Key) == state.Value)).ToArray();
                    Require(records.Length > 0 && records.Length <= 2048, "Prepared particle eye-bank proof requires complete selected compatibility MONO stages.");
                    return records;
                }
                byte[] Program(AssetTypeValueField record)
                {
                    int index = Number(record, "m_BlobIndex");
                    Require(index >= report.OriginalProgramCount && index < programs.Length, "Prepared particle MONO eye-bank record has no exact added program.");
                    return ShaderMetadataAccess.ParseProgram(programs[index]).Dxbc;
                }
            });
        // One owned archive and report. Only the last exact selector cohort is retained.
        // Bind always creates a new native owner and selection for the live Material.
        internal sealed class PreparedParticleShaderEvidence
        {
            private readonly byte[] archive;
            private readonly ShaderConversionReport report;
            private readonly string shaderHash;
            private string[] features;
            private CohortProof last;

            internal PreparedParticleShaderEvidence(byte[] archive, ShaderConversionReport report, string shaderHash)
            { this.archive = archive; this.report = report; this.shaderHash = shaderHash; }

            internal PreviewMonoShaderContract Bind(Material source, long materialId, Material original,
                Func<long, UnityEngine.Object> getter, bool nativeTrail, out CohortProof proof)
            {
                var selection = features == null ? null : Select(features);
                if (last == null || !last.Matches(selection.States))
                {
                    string[] domain = features;
                    var prototype = WithMaterialTree(archive, report, (tree, assets, manager) =>
                    {
                        if (PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness)) != shaderHash
                            || !HasNativeAuthoredMaterialGroupReport(report))
                            throw new NotSupportedException("Prepared particle trail needs its exact complete converted source/association proof.");
                        var parsed = Get(tree, "m_ParsedForm"); var subShaders = Items(parsed, "m_SubShaders");
                        var passes = subShaders.Count == 1 ? Items(subShaders[0], "m_Passes") : null;
                        if (passes == null || passes.Count < 1 || passes.Count > 2 || passes.Any(pass => Number(pass, "m_Type") != 0)
                            || !HasNoNonModifiableTextures(tree))
                            throw new NotSupportedException("Prepared particle trail needs its complete ordinary source color and optional retained caster topology.");
                        bool legacy = UsesLegacyKeywordSchema(tree); var pass = passes[0];
                        domain = domain ?? ReadMaterialFeatureCohorts(pass, legacy).Features;
                        selection = selection ?? Select(domain);
                        var groups = ReadNativeRendererMaterialGroupProof(tree, assets, manager, report, new[] { 0 }, false, true,
                            selectedFeatureStates: selection.States, nativeTrail: nativeTrail);
                        ValidateAuthoredMaterialStageAssociations(tree, pass, report, legacy, assets.file.Metadata.UnityVersion,
                            groups.Properties, requireWholeShaderCoverage: false, mixedGroups: nativeTrail);
                        return ReadNativeAuthoredMaterialPass(tree, assets, manager, report, selection.States, groups.Properties, 0, nativeTrail);
                    });
                    last = new CohortProof(prototype, selection.States);
                    features = domain;
                }
                proof = last;
                var fields = new PreviewStoredNativeMaterialFields(materialId, proof.MaterialFields);
                var contract = proof.Prototype.WithStoredNativeMaterialFieldOwner(source.shader, original, getter, fields);
                contract.MaterialPassSelection = selection;
                return contract;

                PreviewMaterialPassSelection Select(string[] domain)
                    => new PreviewMaterialPassSelection(source, domain, Array.Empty<string>(), nativeAuthoredGroups: true);
            }

            internal PreviewMonoShaderContract ApplyInheritance(PreviewMonoShaderContract contract, CohortProof proof)
                => proof.Inheritance.Apply(archive, contract);

            internal void ProveUnreadEyeBank(CohortProof proof)
            {
                if (proof.UnreadEyeBank) return;
                ProveXrNativeArrayInputBanks(archive, report, new[] { proof.Prototype.PassIndex }, proof.States);
                ProvePreparedParticleMonoEyeBankUnread(archive, report, proof.States);
                proof.UnreadEyeBank = true;
            }

            internal sealed class CohortProof
            {
                internal readonly PreviewMonoShaderContract Prototype;
                internal readonly IReadOnlyDictionary<string, bool> States;
                internal readonly string[] MaterialFields;
                internal readonly PreviewNativeVertexInputInheritance Inheritance = new PreviewNativeVertexInputInheritance();
                internal bool UnreadEyeBank;

                internal CohortProof(PreviewMonoShaderContract prototype, IReadOnlyDictionary<string, bool> states)
                {
                    Prototype = prototype; States = states;
                    MaterialFields = prototype.Buffers.Where(bank => prototype.RetainsNativeMaterialBuffer(bank.Name))
                        .SelectMany(bank => bank.Fields).Select(field => field.Name).ToArray();
                }

                internal bool Matches(IReadOnlyDictionary<string, bool> states) => states.Count == States.Count
                    && States.All(state => states.TryGetValue(state.Key, out bool value) && value == state.Value);
            }
        }
    }
}
