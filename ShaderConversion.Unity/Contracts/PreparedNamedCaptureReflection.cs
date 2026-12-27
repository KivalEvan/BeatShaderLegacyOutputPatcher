using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // This qualifies one input family, independently of the shader's name, camera
    // queue, capture, SH, LPPV and lighting obligations. It allocates no native bank.
    internal sealed class PreparedNamedCaptureReflectionProof
    {
        private const string BankName = "UnityReflectionProbes";
        private static readonly string[] Cubes = { "unity_SpecCube0", "unity_SpecCube1" };
        private readonly ShaderConversionReport report;
        private readonly IReadOnlyList<ShaderRuntimeRequirement> requirements;
        private readonly PreviewMonoShaderContract.Buffer bank;
        private readonly ShaderRuntimeRequirement bankRequirement;
        private readonly PreviewMonoShaderContract.TextureInput[] cubes;
        private readonly string[] cubeNames;
        private readonly int sourcePass;
        private readonly string layoutId;
        private readonly StaticMonoCaptureReflectionProof staticSource;
        private readonly IReadOnlyDictionary<int, ShaderRuntimeRequirement[]> originalSpiSources;
        internal IReadOnlyList<ShaderRuntimeRequirement> Requirements => requirements;
        internal string NativeBank { get; }
        internal IReadOnlyList<string> NativeResources { get; }

        private PreparedNamedCaptureReflectionProof(PreviewMonoShaderContract contract,
            ShaderRuntimeRequirement[] banks, ShaderRuntimeRequirement[] textures, StaticMonoCaptureReflectionProof staticSource,
            IReadOnlyDictionary<int, ShaderRuntimeRequirement[]> originalSpiSources)
        {
            report = contract.Report; bankRequirement = banks.FirstOrDefault(); this.staticSource = staticSource;
            this.originalSpiSources = originalSpiSources;
            layoutId = bankRequirement?.NativeBuffer.LayoutId;
            bank = contract.Buffers.SingleOrDefault(buffer => buffer.Name == BankName);
            NativeBank = bank == null ? null : BankName + "/" + bank.Bytes;
            cubes = Cubes.Select(name => contract.Textures.SingleOrDefault(texture => texture.Name == name))
                .Where(texture => texture != null).ToArray();
            cubeNames = cubes.Select(texture => texture.Name).ToArray();
            NativeResources = Array.AsReadOnly(cubeNames);
            sourcePass = contract.Capture.SourceOrdinaryPass;
            requirements = Array.AsReadOnly(banks.Concat(textures).ToArray());
        }

        // The contract must already have been read from its authenticated complete
        // capture artifact. This checks the selected declaration against that same
        // report's typed source-pass descriptors; spelling alone cannot grant it.
        internal static PreparedNamedCaptureReflectionProof TryRead(PreviewMonoShaderContract contract)
            => TryReadStaticSource(contract, null);

        internal static IReadOnlyDictionary<int, ShaderRuntimeRequirement[]> ReadOriginalSpiSources(
            OriginalSpiCaptureCameraAliasProof camera, AssetTypeValueField original, string version)
        {
            camera.ValidateSource(original, camera.Report);
            var programs = ShaderMetadataAccess.ReadLayout(original, ShaderSerializationSchema.Read(original).EntrySize, version, true, false)
                .TargetPrograms;
            var result = new Dictionary<int, ShaderRuntimeRequirement[]>();
            foreach (var occurrence in camera.SelectedOccurrences)
            {
                var bank = occurrence.RequiredNativeGroups.SingleOrDefault(value => value.Layout.SourceBufferName == BankName);
                var source = occurrence.Source;
                var textures = source.Textures.Where(value => Cubes.Contains(value.BindingName)).ToArray();
                if (bank == null && textures.Length == 0) continue;
                if (occurrence.Stage != 0 || bank?.Layout.Members.Any(value => value.IsMaterialProperty) == true)
                    throw new NotSupportedException("Original-SPI capture reflection requires fragment-owned native probe inputs.");
                try
                {
                    var services = new List<ShaderRuntimeRequirement>();
                    if (bank != null)
                    {
                        var layout = LegacyNativePerDrawProfiles.PreserveReflection(LegacyNativePerDrawProfiles.Create(
                            BankName, bank.Layout.ByteSize, bank.Layout.Members.Select(value => value.Parameter)));
                        services.Add(new ShaderRuntimeRequirement(LegacyNativePerDrawServices.ReflectionBufferRequirement,
                            BankName, "Retained original-SPI reflection bank for the stock renderer list.", 0, 1, nativeBuffer: layout));
                    }
                    if (textures.Length != 0)
                    {
                        var code = ShaderMetadataAccess.ParseProgram(programs[occurrence.ProgramIndex]).Dxbc;
                        foreach (var texture in textures)
                        {
                            var samplers = D3D11TextureSamplerBindings.ReadPixelTextureSamplers(code,
                                source.Plan.Textures, source.Plan.Samplers, texture.Register);
                            if (texture.SamplerRegister < -1
                                || texture.SamplerRegister >= 0 && samplers.Any(slot => slot != texture.SamplerRegister)
                                || samplers.Any(slot => textures.Count(owner => owner.SamplerRegister == slot && owner.UnityDimension == 4) != 1
                                    || source.Textures.Count(owner => owner.SamplerRegister == slot) != 1
                                    || source.InlineSamplers.Any(sampler => sampler.Register == slot)))
                                throw new NotSupportedException("Original-SPI capture reflection has no unique native cube sampler owner.");
                            services.Add(new ShaderRuntimeRequirement(LegacyNativePerDrawServices.TextureRequirement, texture.BindingName,
                                "Retained original-SPI native reflection cube and sampler.", 0, 1,
                                nativeTexture: LegacyNativePerDrawProfiles.Texture(texture.BindingName, texture.UnityDimension)));
                        }
                    }
                    result.Add(occurrence.ProgramIndex, services.ToArray());
                }
                catch (UnsupportedProgramException error) { throw new NotSupportedException(error.Message, error); }
                catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            }
            return result.Count == 0 ? null : new System.Collections.ObjectModel.ReadOnlyDictionary<int, ShaderRuntimeRequirement[]>(result);
        }

        internal static PreparedNamedCaptureReflectionProof TryReadStaticSource(PreviewMonoShaderContract contract,
            StaticMonoCaptureReflectionProof staticSource, IReadOnlyDictionary<int, ShaderRuntimeRequirement[]> originalSpiSources = null)
        {
            if (contract == null) throw new ArgumentNullException(nameof(contract));
            bool bankPresent = contract.Buffers.Any(buffer => buffer.Name == BankName);
            bool cubePresent = contract.Textures.Any(texture => Cubes.Contains(texture.Name));
            if (!bankPresent && !cubePresent) return null;
            if (contract.Capture == null || !contract.Capture.Named || contract.Capture.SourceOrdinaryPass < 0)
                throw new NotSupportedException("Native capture reflection needs its exact authenticated source continuation.");
            var declarations = contract.Buffers.Where(buffer => buffer.Name == BankName).ToArray();
            var resources = contract.Textures.Where(texture => Cubes.Contains(texture.Name)).ToArray();
            if (declarations.Length > 1 || resources.Any(texture => texture.Dimension != 4)
                || resources.Select(texture => texture.Name).Distinct(StringComparer.Ordinal).Count() != resources.Length)
                throw new NotSupportedException("Native capture reflection needs its unchanged unique bank/cube declarations.");

            var source = contract.Report.RuntimeRequirements.Where(requirement => requirement.SubShaderIndex == 0
                && requirement.PassIndex == contract.Capture.SourceOrdinaryPass).ToArray();
            originalSpiSources = originalSpiSources ?? contract.PreparedNamedCaptureMaterial?.Prepared.Shader.OriginalSpiReflectionSources;
            staticSource = staticSource ?? contract.PreparedNamedCaptureMaterial?.Prepared.Shader.StaticReflectionSource;
            if (!source.Any(requirement => requirement.Kind == LegacyNativePerDrawServices.ReflectionBufferRequirement) && staticSource != null)
            {
                staticSource.Validate(contract.Report,
                    contract.PreparedNamedCaptureMaterial?.Prepared.Shader.SourceShaderSha256 ?? staticSource.SourceShaderSha256,
                    contract.Capture.SourceOrdinaryPass);
                source = staticSource.CopyReflectionRequirements();
            }
            else staticSource = null;
            if (originalSpiSources != null && staticSource == null && !source.Any(LegacyNativePerDrawServices.IsNativeRequirement))
                source = contract.CapturePixelPrograms.Where(originalSpiSources.ContainsKey)
                    .SelectMany(index => originalSpiSources[index]).ToArray();
            else originalSpiSources = null;
            var banks = source.Where(requirement => requirement.Kind == LegacyNativePerDrawServices.ReflectionBufferRequirement).ToArray();
            var textures = source.Where(requirement => requirement.Kind == LegacyNativePerDrawServices.TextureRequirement).ToArray();
            // Compiled cube sampling can have no HDR/box buffer and can use either
            // cube independently. Absence must agree in both authenticated views;
            // every present bank field/resource keeps its exact source descriptor.
            if (bankPresent != (banks.Length != 0)
                || banks.Select(value => value.NativeBuffer?.LayoutId).Distinct(StringComparer.Ordinal).Count() > 1)
                throw new NotSupportedException("Native capture reflection bank declaration and complete typed source descriptors disagree.");
            foreach (var value in banks) RequireBank(declarations[0], value);
            if (!new HashSet<string>(resources.Select(texture => texture.Name), StringComparer.Ordinal)
                .SetEquals(textures.Select(value => value.BindingName))
                || textures.Any(value => !LegacyNativePerDrawServices.Validate(value, out _)
                    || value.NativeTexture == null || string.IsNullOrEmpty(value.NativeTexture.RequiredValue)))
                throw new NotSupportedException("Native capture reflection cube declarations and complete typed source descriptors disagree.");
            return new PreparedNamedCaptureReflectionProof(contract, banks, textures, staticSource, originalSpiSources);
        }

        internal bool Supplies(PreviewMonoShaderContract.Buffer buffer)
        {
            if (buffer.Name != BankName) return false;
            if (!ReferenceEquals(buffer, bank))
                throw new NotSupportedException("Native capture reflection cannot certify another contract's bank declaration.");
            // The exact descriptor was qualified on preparation. The slot's cold
            // structural validation owns rechecking it; draw-time routing needs
            // only this immutable declaration's identity.
            return true;
        }
        internal bool Supplies(PreviewMonoShaderContract.TextureInput texture)
        {
            if (!Cubes.Contains(texture.Name)) return false;
            if (!cubes.Contains(texture) || texture.Dimension != 4)
                throw new NotSupportedException("Native reflection cube declaration identity/dimension changed.");
            return true;
        }
        internal void Validate(PreviewMonoShaderContract contract)
        {
            if (contract?.PreparedNamedCaptureSlot?.Validation.RequiresStructuralValidation == false) return;
            if (!ReferenceEquals(contract.Report, report) || contract.Capture?.SourceOrdinaryPass != sourcePass
                || contract.Buffers.Count(value => value.Name == BankName) != (bank == null ? 0 : 1)
                || bank != null && !contract.Buffers.Contains(bank)
                || contract.Textures.Count(texture => Cubes.Contains(texture.Name)) != cubes.Length
                || !cubes.All(cube => contract.Textures.Contains(cube) && contract.Textures.Count(value => value.Name == cube.Name) == 1)
                || bankRequirement?.NativeBuffer.LayoutId != layoutId
                || originalSpiSources != null && !ReferenceEquals(originalSpiSources,
                    contract.PreparedNamedCaptureMaterial?.Prepared.Shader.OriginalSpiReflectionSources)
                || staticSource == null && originalSpiSources == null && !requirements.All(value => report.RuntimeRequirements.Contains(value)))
                throw new NotSupportedException("Prepared capture lost its exact typed original reflection descriptors.");
            staticSource?.Validate(report,
                contract.PreparedNamedCaptureMaterial?.Prepared.Shader.SourceShaderSha256 ?? staticSource.SourceShaderSha256, sourcePass);
            if (bank != null) RequireBank(bank, bankRequirement);
            for (int index = 0; index < cubes.Length; index++)
                if (cubes[index].Name != cubeNames[index] || cubes[index].Dimension != 4)
                    throw new NotSupportedException("Prepared capture changed an authenticated native cube declaration.");
        }
        internal static void RequireSelectedNoProbeLighting(PreviewMonoShaderContract contract)
        {
            if (contract.MaterialPassSelection == null)
                throw new NotSupportedException("Capture reflection needs the exact resolved Material feature cohort.");
            if (contract.MaterialPassSelection.States.TryGetValue("LIGHTPROBE_SH", out bool sh) && sh
                || contract.Buffers.Any(buffer => buffer.Name == "UnityProbeVolume"
                    || buffer.Fields.Any(field => field.Name.StartsWith("unity_SH", StringComparison.Ordinal)
                        && !field.UnreadByProgram && !field.UnconsumedVarying))
                || contract.Textures.Any(texture => texture.Name == "unity_ProbeVolumeSH"))
                throw new NotSupportedException("The selected capture cohort needs its independent SH/LPPV producer; reflection flags do not fulfill it.");
        }
        private static void RequireBank(PreviewMonoShaderContract.Buffer bank, ShaderRuntimeRequirement requirement)
        {
            var descriptor = requirement?.NativeBuffer;
            if (!LegacyNativePerDrawServices.Validate(requirement, out _) || bank == null || bank.Name != BankName
                || descriptor == null || bank.Bytes != descriptor.ByteSize || bank.Fields.Length != descriptor.Members.Count
                || bank.Fields.Any(field => descriptor.Members.Count(member => member.Parameter.Semantic == field.Name
                    && member.Parameter.ByteOffset == field.Offset && (int)member.Parameter.NumericType == field.Type
                    && member.Parameter.ComponentCount == field.Components && member.Parameter.MatrixRows == field.Rows
                    && member.Parameter.ArrayCount == field.ArraySize && field.Count == 1) != 1)
                || bank.Fields.Select(field => field.Name).Distinct(StringComparer.Ordinal).Count() != bank.Fields.Length)
                throw new NotSupportedException("Native capture reflection needs its complete unchanged typed source bank layout.");
        }
    }

    // Unlike PreviewNativeReflectionInputs, this owns no companion Renderer and
    // no rendering-layer bit. The complete original static array stays native.
    internal sealed class PreparedNamedCaptureReflectionInputs
    {
        private static readonly string[] CubeNames = { "unity_SpecCube0", "unity_SpecCube1" };
        private readonly PreparedNamedCaptureSlot slot;
        private readonly PreparedNamedCaptureReflectionProof proof;
        private readonly Shader originalShader, privateShader;
        private readonly ReflectionProbeUsage reflectionUsage;
        private readonly LightProbeUsage lightUsage;
        private readonly Transform anchor;
        private readonly GameObject volume;
        private PinnedStockCaptureReflectionProducer.Observation? producerObservation;
        private long producerObservations;
        internal PreparedNamedCaptureReflectionInputs(PreparedNamedCaptureSlot slot)
        {
            this.slot = slot ?? throw new ArgumentNullException(nameof(slot));
            proof = PreparedNamedCaptureReflectionProof.TryRead(slot.Contract)
                ?? throw new NotSupportedException("The selected capture has no typed reflection input family.");
            reflectionUsage = slot.Renderer.reflectionProbeUsage; lightUsage = slot.Renderer.lightProbeUsage;
            anchor = slot.Renderer.probeAnchor; volume = slot.Renderer.lightProbeProxyVolumeOverride;
            originalShader = slot.Owner.OriginalShader; privateShader = slot.Owner.PrivateShader;
            // This player lifetime has no Shader reimport. Only declarations are
            // immutable; every Material identity and override remains live below.
            RequireNoDeclaredCubes(originalShader);
            if (privateShader != originalShader) RequireNoDeclaredCubes(privateShader);
            Validate(null);
        }
        internal bool Supplies(PreviewMonoShaderContract.Buffer buffer) => proof.Supplies(buffer);
        internal bool Supplies(PreviewMonoShaderContract.TextureInput texture) => proof.Supplies(texture);
        internal void Validate(Material copy)
        {
            if (!slot.Validation.RequiresStructuralValidation) return;
            slot.ValidateSource();
            if (slot.Contract.PreparedCurrentProbe != null)
            {
                slot.Contract.PreparedCurrentProbe.ValidateAfterSource(slot.Contract);
                slot.ValidateCurrentProbeStateAfterSource();
            }
            ValidateAfterSourceAndProbe(copy);
        }
        // Requires this slot's fresh source and any probe binding/configuration checks
        // in the same callback-free read prefix. Material and reflection state stay live.
        internal void ValidateAfterSourceAndProbe(Material copy)
        {
            if (!slot.Validation.RequiresStructuralValidation) return;
            proof.Validate(slot.Contract);
            if (slot.Contract.PreparedCurrentProbe == null)
                PreparedNamedCaptureReflectionProof.RequireSelectedNoProbeLighting(slot.Contract);
            var renderer = slot.Renderer; var source = slot.Source;
            if (!renderer || renderer.HasPropertyBlock() && (slot.RetainedPublication as RetainedStockCapturePublication)?.Animation?.Renderer != renderer
                || renderer.reflectionProbeUsage != reflectionUsage
                || renderer.lightProbeUsage != lightUsage || renderer.probeAnchor != anchor
                || renderer.lightProbeProxyVolumeOverride != volume || !source
                || copy && copy.shader != slot.Owner.PrivateShader)
                throw new NotSupportedException("Native capture reflection lost its exact unmodified renderer/probe/Material boundary.");
            ValidateMaterial(slot.Owner.Source, originalShader);
            if (source != slot.Owner.Source) ValidateMaterial(source, originalShader);
            if (copy) ValidateMaterial(copy, privateShader);
            LegacyNativePerDrawServices.ValidateRenderer(renderer, slot.Slot, proof.Requirements);
            var publication = slot.RetainedPublication;
            if (publication?.IsSealed == true)
            {
                publication.ValidatePublishedNativeState();
                LegacyNativePerDrawServices.ValidateRenderer(publication.Renderer, slot.Slot, proof.Requirements);
            }
        }
        private static void RequireNoDeclaredCubes(Shader shader)
        {
            if (!shader) throw new NotSupportedException("Native capture reflection lost its exact live original/private Shader.");
            int count = shader.GetPropertyCount();
            for (int index = 0; index < count; index++)
            {
                string name = shader.GetPropertyName(index);
                if (name == CubeNames[0] || name == CubeNames[1])
                    throw new NotSupportedException("Native capture reflection cannot replace an authored Material cube property: " + name + ".");
            }
        }
        private static void ValidateMaterial(Material material, Shader expectedShader)
        {
            if (!material || !expectedShader || material.shader != expectedShader)
                throw new NotSupportedException("Native capture reflection lost its exact Material original/private Shader identity.");
            if (!material.GetConstantBuffer("UnityReflectionProbes").Equals(default(GraphicsBufferHandle)))
                throw new NotSupportedException("Native capture reflection cannot replace an authored Material bank override.");
            foreach (string name in CubeNames)
            {
                if (material.HasProperty(name) && material.GetTexture(name))
                    throw new NotSupportedException("Native capture reflection cannot replace an authored Material cube override: " + name + ".");
            }
        }
        internal void ObserveProducer(PinnedStockCaptureReflectionProducer.Observation observation)
        {
            if (!observation.IsValid) throw new ArgumentNullException(nameof(observation));
            Validate(null); producerObservation = observation; producerObservations++;
        }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["SourceRendererId"] = slot.Renderer ? slot.Renderer.GetInstanceID() : 0,
            ["PublishedRendererId"] = slot.PublishedRenderer ? slot.PublishedRenderer.GetInstanceID() : 0,
            ["MaterialSlot"] = slot.Slot, ["MaterialPathId"] = slot.Owner.Prepared.MaterialPathId,
            ["SourceShaderSha256"] = slot.Owner.Prepared.Shader.SourceShaderSha256,
            ["NativeBuffer"] = proof.NativeBank, ["NativeResources"] = proof.NativeResources,
            ["Producer"] = "Exact stock DrawObjectsPass RendererList; native per-renderer probe selection, box coordinates, blend/HDR and cube/sampler binding",
            ["CompanionRendererAllocated"] = false, ["NativeBankOrCubeOverridesAssigned"] = false,
            ["StockProducerObservations"] = producerObservations, ["LastStockProducerObservation"] = producerObservation?.Diagnostics(),
            ["AllCompatibilityCohortsCurrentSh"] = slot.Contract.PreparedCurrentProbe != null,
            ["LiveLppvAdmitted"] = false, ["ExactGpuBindingObserved"] = false, ["GeneralRuntimeAdmissionAllowed"] = false
        };
    }
}
