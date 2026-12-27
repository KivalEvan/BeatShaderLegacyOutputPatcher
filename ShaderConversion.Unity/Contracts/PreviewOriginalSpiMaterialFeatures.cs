using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal bool OriginalSpiFeatureSelection;
        internal static bool TryReadOriginalSpiMaterialFeatureFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, PreviewMaterialArtifactSnapshot snapshot)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            family = null;
            if (!report.RuntimeRequirements.Any(requirement => requirement.OriginalSpiSource != null)) return false;
            if (report.RuntimeRequirements.Where(requirement => requirement.OriginalSpiSource != null)
                .SelectMany(requirement => requirement.OriginalSpiSource.Buffers).Where(buffer => buffer.Layout.SourceBufferName == "$Globals")
                .SelectMany(buffer => buffer.Layout.Members).Any(member => member.Parameter.NumericType != UnityShaderNumericType.Float32
                    || member.Parameter.MatrixRows != 0 || member.Parameter.ArrayCount != 0)) return false;
            family = WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var parsed = Get(tree, "m_ParsedForm"); var subs = Items(parsed, "m_SubShaders");
                if (ReadSerializationSchema(tree).IsPlayer || subs.Count != 1 || Items(subs[0], "m_Passes").Count != 1) return null;
                bool legacy = UsesLegacyKeywordSchema(tree);
                var pass = Items(subs[0], "m_Passes")[0];
                if (!IsAssociatedCameraPass(pass, legacy)) return null;
                pass = OriginalSpiNativePass(tree);
                var cohorts = ReadMaterialFeatureCohorts(pass, legacy);
                if (cohorts.Features.Length == 0 || cohorts.RetainsInstancing || cohorts.Features.Any(IsObjectInstancingSelector)) return null;
                var carrierProofs = ReadOriginalSpiCarrierProofs(tree, pass, report, legacy);
                ValidateOriginalSpiNativeSources(tree, pass, report, legacy, carrierProofs);
                var scopes = ReadAssociatedCameraKeywordScopes(pass, legacy, cohorts.Features);
                foreach (var states in cohorts.States)
                    ReadOriginalSpiMaterialContract(tree, report, states, carrierProofs);
                var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Where(info =>
                {
                    var owner = manager.GetBaseField(assets, info);
                    return Number(Get(owner, "m_Shader"), "m_FileID") == 0
                        && Get(Get(owner, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId;
                }).Select(info => info.PathId).ToArray();
                Require(owners.Length != 0, "Original-SPI feature family requires exact stored local Material owners.");
                return new PreviewMaterialPassFamily(bytes, report, new[] { 0 }, cohorts.Features, Array.Empty<string>(),
                    retainOriginalInstancingCapability: true, snapshot: snapshot,
                    keywordOverridability: scopes, associatedCameraMaterialOwners: owners, originalSpiFeatures: true);
            });
            return family != null;
        }

        internal static PreviewMonoShaderContract[] ReadOriginalSpiMaterialPasses(byte[] bytes, ShaderConversionReport report,
            IReadOnlyDictionary<string, bool> states, long storedOwnerPathId)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var pass = OriginalSpiNativePass(tree); bool legacy = UsesLegacyKeywordSchema(tree);
                var carrierProofs = ReadOriginalSpiCarrierProofs(tree, pass, report, legacy);
                ValidateOriginalSpiNativeSources(tree, pass, report, legacy, carrierProofs);
                var cohorts = ReadMaterialFeatureCohorts(pass, legacy);
                Require(cohorts.Features.Length != 0 && !cohorts.RetainsInstancing && states != null
                    && new HashSet<string>(cohorts.Features, StringComparer.Ordinal).SetEquals(states.Keys),
                    "Original-SPI camera features require every actual non-object-instanced selector.");
                var contract = ReadOriginalSpiMaterialContract(tree, report, states, carrierProofs);
                if (contract.CurrentBloomFog)
                    RequireOriginalSpiBloomInputAbsence(tree, assets, manager, report, contract, storedOwnerPathId);
                contract.MaterialTextureDefaults = ReadMaterialTextureDefaults(tree, new[] { contract });
                ReadOptionalNativeGlobalTextures(contract, tree, assets, manager);
                return new[] { contract };
            });

        private static PreviewMonoShaderContract ReadOriginalSpiMaterialContract(AssetTypeValueField tree,
            ShaderConversionReport report, IReadOnlyDictionary<string, bool> states, OriginalSpiCarrierProofs carrierProofs)
        {
            var pass = OriginalSpiNativePass(tree); bool legacy = UsesLegacyKeywordSchema(tree);
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            var sources = report.RuntimeRequirements.Where(requirement => requirement.OriginalSpiSource != null).ToArray();
            var selected = new[] { "progVertex", "progFragment" }.SelectMany(stage =>
                SelectedFlatSpiRecords(pass, names, legacy, states, stage).Select(record =>
                    sources[Number(record, "m_BlobIndex") - report.OriginalProgramCount].OriginalSpiSource)).ToArray();
            Require(selected.Length != 0 && selected.All(source => source.LinkedOriginalProgramIndices.Any(index =>
                selected.Any(peer => peer.Plan.Stage != source.Plan.Stage && peer.OriginalProgramIndex == index))),
                "Selected original-SPI stage has no selected proved producer/consumer link.");
            var contract = ReadTree(tree, report, legacy, 0, states);
            Require(contract.HasNonInstancedViewer && contract.Capture == null && !contract.OriginalSpsView
                && !contract.Original2021DiagnosticView && !contract.TriangleGeometryStage
                && !contract.Buffers.Any(buffer => buffer.DeferredOriginalInstancing),
                "Original-SPI camera features require their complete ordinary selected current-input layout.");
            contract.CurrentBloomFog = QualifyOriginalSpiCurrentBloomFog(tree, report, contract, states, carrierProofs);
            contract.CurrentBloomNeedsFogValues = contract.CurrentBloomFog
                && contract.Buffers.SelectMany(buffer => buffer.Fields).Any(field => !field.UnreadByProgram && !field.UnconsumedVarying
                    && BloomFogValueNames.Contains(field.Name));
            RequireAssociatedCameraFieldProviders(contract, Get(tree, "m_ParsedForm"), states);
            contract.AssociatedCameraFeatureSelection = true;
            contract.OriginalSpiFeatureSelection = true;
            return contract;
        }

        private static bool QualifyOriginalSpiCurrentBloomFog(AssetTypeValueField tree, ShaderConversionReport report,
            PreviewMonoShaderContract contract, IReadOnlyDictionary<string, bool> states, OriginalSpiCarrierProofs carrierProofs)
        {
            bool bloom = contract.Textures.Any(texture => texture.Name == BloomTextureName)
                || contract.Buffers.SelectMany(buffer => buffer.Fields).Any(field => !field.UnreadByProgram && !field.UnconsumedVarying
                    && (field.Name == BloomRatioName || field.Name == BloomEyeName || BloomFogValueNames.Contains(field.Name)));
            if (!bloom) return false;
            var properties = new HashSet<string>(Items(Get(Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props")
                .Select(property => Get(property, "m_Name").AsString), StringComparer.Ordinal);
            Require(!properties.Overlaps(new[] { BloomTextureName, BloomRatioName, BloomEyeName }.Concat(BloomFogValueNames))
                && HasNoNonModifiableTextures(tree), "Original-SPI bloom cannot replace authored or immutable input properties.");
            foreach (var group in contract.Buffers)
            foreach (var field in group.Fields.Where(field => field.Name == BloomRatioName || field.Name == BloomEyeName
                || BloomFogValueNames.Contains(field.Name)))
                Require(group.Name == "$Globals" && field.Type == 0 && field.Rows == 0 && field.Count == 1 && field.ArraySize == 0
                    && field.Components == (field.Name == BloomRatioName ? 2 : 1), "Original-SPI bloom has a different Float32 source ABI.");
            var pass = OriginalSpiNativePass(tree); bool legacy = UsesLegacyKeywordSchema(tree);
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            var programs = ReadFlatSpiCapturePrograms(tree, ReadSerializationSchema(tree).EntrySize);
            var sources = report.RuntimeRequirements.Where(requirement => requirement.OriginalSpiSource != null).ToArray();
            BufferScalarLocation Location(AssetTypeValueField record, string groupName, string fieldName, int components, int lane = 0)
            {
                var groups = Items(record, "m_ConstantBuffers").Where(group => Name(group, names) == groupName).ToArray();
                Require(groups.Length == 1, "Original-SPI bloom coordinate source has no unique native group: " + groupName);
                var fields = Items(groups[0], "m_VectorParams").Where(field => Name(field, names) == fieldName).ToArray();
                Require(fields.Length == 1 && Number(fields[0], "m_Dim") == components && Number(fields[0], "m_Type") == 0
                    && Number(fields[0], "m_ArraySize") == 0, "Original-SPI bloom coordinate source field type differs: " + fieldName);
                var bindings = Items(record, "m_ConstantBufferBindings").Where(binding => Name(binding, names) == groupName).ToArray();
                Require(bindings.Length == 1, "Original-SPI bloom coordinate source binding is ambiguous.");
                int offset = checked(Number(fields[0], "m_Index") + 4 * lane);
                return new BufferScalarLocation(Number(bindings[0], "m_Index"), offset / 16, offset % 16 / 4);
            }
            var semantics = new HashSet<Tuple<string, int>>();
            var projections = new HashSet<bool>();
            foreach (var vertex in SelectedFlatSpiRecords(pass, names, legacy, states, "progVertex"))
            {
                var source = sources[Number(vertex, "m_BlobIndex") - report.OriginalProgramCount].OriginalSpiSource;
                var peers = carrierProofs.Peers(source);
                foreach (int index in new[] { source.OriginalProgramIndex, Number(vertex, "m_BlobIndex") })
                {
                    byte[] code = FlatSpiCode(programs[index]);
                    var fragments = carrierProofs.Programs(source, index != source.OriginalProgramIndex);
                    var plans = carrierProofs.Plans(source);
                    var proof = D3D11ProgramRetargeter.ValidateInstancedBloomFogCoordinates(code, source.Plan,
                        fragments, plans,
                        Location(vertex, "$Globals", BloomRatioName, 2), Location(vertex, "$Globals", BloomRatioName, 2, 1),
                        Location(vertex, "$Globals", BloomEyeName, 1), Location(vertex, "UnityPerCamera", "_ProjectionParams", 4),
                        out string semantic, out int semanticIndex);
                    bool projective = false;
                    if (!proof.Success && proof.RejectionKind == ProgramRejectionKind.Unsupported)
                    {
                        var resources = peers.Select(peer => peer.Textures.Where(texture => texture.BindingName == BloomTextureName).ToArray()).ToArray();
                        Require(resources.All(resource => resource.Length == 1), "Projective original-SPI bloom requires each complete companion's exact resource metadata.");
                        proof = D3D11ProgramRetargeter.ValidateOriginalSpiProjectedBloomFog(code, source.Plan, fragments, plans,
                            resources.Select(resource => resource[0].Register).ToArray(), resources.Select(resource => resource[0].SamplerRegister).ToArray(),
                            Location(vertex, "$Globals", BloomRatioName, 2), Location(vertex, "$Globals", BloomRatioName, 2, 1),
                            Location(vertex, "$Globals", BloomEyeName, 1), Location(vertex, "UnityPerCamera", "_ProjectionParams", 4),
                            out semantic, out semanticIndex);
                        projective = proof.Success;
                    }
                    Require(proof.Success, "Original-SPI selected bloom coordinate proof failed: " + string.Join("; ", proof.Diagnostics));
                    projections.Add(projective);
                    semantics.Add(Tuple.Create(semantic, semanticIndex));
                }
            }
            Require(semantics.Count == 1 && projections.Count == 1, "Original-SPI source/added cohorts disagree on their selected bloom projection or varying.");
            var varying = semantics.Single();
            foreach (var pixel in SelectedFlatSpiRecords(pass, names, legacy, states, "progFragment"))
            {
                var source = sources[Number(pixel, "m_BlobIndex") - report.OriginalProgramCount].OriginalSpiSource;
                var textures = Items(pixel, "m_TextureParams").Where(texture => Name(texture, names) == BloomTextureName).ToArray();
                Require(textures.Length == 1 && Number(textures[0], "m_Dim") == 2 && !Get(textures[0], "m_MultiSampled").AsBool,
                    "Original-SPI selected bloom fragment resource is absent or not Texture2D.");
                if (projections.Single()) continue; // The paired proof already checked every original and added companion's projected sample.
                foreach (int index in new[] { source.OriginalProgramIndex, Number(pixel, "m_BlobIndex") })
                {
                    var proof = D3D11ProgramRetargeter.ValidateLegacyBloomFogSample(FlatSpiCode(programs[index]), source.Plan, varying.Item1, varying.Item2,
                        Number(textures[0], "m_Index"), Number(textures[0], "m_SamplerIndex"));
                    Require(proof.Success, "Original-SPI selected bloom sample proof failed: " + string.Join("; ", proof.Diagnostics));
                }
            }
            return true;
        }

        private static void RequireOriginalSpiBloomInputAbsence(AssetTypeValueField tree, AssetsFileInstance assets,
            AssetsManager manager, ShaderConversionReport report, PreviewMonoShaderContract contract, long storedOwnerPathId)
        {
            var infos = assets.file.GetAssetsOfType(AssetClassID.Material).Where(info => info.PathId == storedOwnerPathId).ToArray();
            Require(infos.Length == 1, "Selected original-SPI bloom has no exact stored Material owner.");
            var owner = manager.GetBaseField(assets, infos[0]);
            Require(Number(Get(owner, "m_Shader"), "m_FileID") == 0
                && Get(Get(owner, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId,
                "Selected original-SPI bloom owner belongs to another Shader.");
            var inputs = new HashSet<string>(contract.Buffers.SelectMany(buffer => buffer.Fields)
                .Where(field => !field.UnreadByProgram && !field.UnconsumedVarying && (field.Name == BloomRatioName
                    || field.Name == BloomEyeName || BloomFogValueNames.Contains(field.Name))).Select(field => field.Name), StringComparer.Ordinal);
            inputs.Add(BloomTextureName);
            RequireStoredUnexposedInputAbsence(new[] { owner }, inputs);
        }

        private static AssetTypeValueField[] SelectedFlatSpiRecords(AssetTypeValueField pass, Dictionary<long, string> names,
            bool legacy, IReadOnlyDictionary<string, bool> states, string stage)
        {
            var added = Items(Get(pass, stage), "m_SubPrograms").Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)).ToArray();
            var domain = new HashSet<string>(added.SelectMany(record => Keywords(record, names, legacy)), StringComparer.Ordinal);
            return added.Where(record => states.All(state => !domain.Contains(state.Key)
                || Keywords(record, names, legacy).Contains(state.Key) == state.Value)).ToArray();
        }

        private static byte[] FlatSpiCode(byte[] program)
            => ShaderMetadataAccess.ParseProgram(program).Dxbc;
    }
    internal sealed partial class PreviewMonoBindings
    {
        private readonly Dictionary<string, GraphicsBufferHandle> originalSpiFeatureBuffers = new Dictionary<string, GraphicsBufferHandle>(StringComparer.Ordinal);

        private void ObserveOriginalSpiFeatureBuffer(string name)
        {
            if (contract.OriginalSpiFeatureSelection) originalSpiFeatureBuffers.Add(name, Copy.GetConstantBuffer(name));
        }

        private void ValidateOriginalSpiFeatureInputs(bool submission = false)
        {
            if (!contract.OriginalSpiFeatureSelection) return;
            if (!diagnosticInputs || contract.AssociatedCameraMaterialOwner == null || !contract.HasRetainedInstancingCapabilityProfile
                || nativeParticleDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw || nativeRendererCaptureDraw
                || nativeStaticRendererDraw || nativeSpriteInputs != null || nativeLineInputs != null || nativeTrailInputs != null)
                throw new NotSupportedException("Original-SPI camera features require their exact owner and qualified controlled static or native skinned input route.");
            if (nativeSkinnedDraw) ValidateNativeSkinnedLayout(contract);
            contract.AssociatedCameraMaterialOwner.Validate(); contract.AssociatedCameraColorCopy?.Validate();
            contract.MaterialPassSelection.Validate(source);
            var original = contract.AssociatedCameraMaterialOwner.Original;
            foreach (var group in contract.Buffers)
            {
                if (!source.GetConstantBuffer(group.Name).Equals(default(GraphicsBufferHandle))
                    || !original.GetConstantBuffer(group.Name).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Original-SPI current inputs cannot replace a source constant-buffer override: " + group.Name + ".");
                if (!Copy) continue;
                var actual = Copy.GetConstantBuffer(group.Name);
                if (nativeSkinnedDraw && group.Name == "UnityPerDraw")
                {
                    // The existing skinned prefix stays engine-owned. The feature
                    // copy must not install a private override for that same group.
                    if (!actual.Equals(default(GraphicsBufferHandle)))
                        throw new NotSupportedException("Original-SPI skinned inputs cannot replace the native per-draw constant buffer.");
                    continue;
                }
                bool owned = originalSpiFeatureBuffers.TryGetValue(group.Name, out var expected) && actual.Equals(expected);
                if (!owned && (submission || !actual.Equals(default(GraphicsBufferHandle))))
                    throw new NotSupportedException("Original-SPI current inputs lost their exact owned constant buffer: " + group.Name + ".");
            }
        }
    }
}
