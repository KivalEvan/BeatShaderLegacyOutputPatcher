using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using ShaderConversion.Core;

namespace ShaderConversion
{
    // Immutable cold source/selector authority. Camera, Material, sampler, image,
    // native draw/ABI and lifetime producers still belong to the consuming SDK.
    internal sealed class PreparedMonoCaptureSource
    {
        internal readonly ShaderConversionReport Report;
        internal readonly OriginalSpiCaptureCameraAliasProof HeadCameraProof;
        internal readonly string SourceShaderSha256, HeadExecutionShaderSha256, TextureName;
        internal int SourceCapturePassIndex => 0;
        internal int SourceOrdinaryPassIndex => 1;
        internal int ExecutionPassIndex => 0;
        internal int TextureDimension => 2;
        internal bool RequiresStereoSelector => false;
        internal bool RuntimeAdmissionAllowed => false;
        internal readonly IReadOnlyList<PreparedMonoCaptureOccurrence> Occurrences;
        internal readonly IReadOnlyList<PreparedMonoCapturePair> Pairs;
        internal readonly bool UsesCaptureTexelSize;
        internal readonly PreparedMonoCaptureTextureBridge TextureBridge;

        internal PreparedMonoCaptureSource(ShaderConversionReport report, OriginalSpiCaptureCameraAliasProof head,
            string executionHash, IReadOnlyList<PreparedMonoCameraAliasProof.CaptureMonoStage> stages,
            Tuple<PreparedMonoCameraAliasProof.CaptureMonoStage, PreparedMonoCameraAliasProof.CaptureMonoStage>[] pairs, PreparedMonoCaptureTextureBridge textureBridge)
        {
            TextureBridge = textureBridge;
            Report = report; HeadCameraProof = head; SourceShaderSha256 = head.SourceShaderSha256;
            HeadExecutionShaderSha256 = executionHash; TextureName = head.CaptureTextureName;
            Occurrences = System.Array.AsReadOnly(stages.Select(stage => new PreparedMonoCaptureOccurrence(stage, TextureName)).ToArray());
            Pairs = System.Array.AsReadOnly(pairs.Select(pair => new PreparedMonoCapturePair(pair.Item1.PrivateIndex, pair.Item2.PrivateIndex)).ToArray());
            UsesCaptureTexelSize = Occurrences.Any(row => row.CaptureTexelSizeRequirements.Count != 0);
        }
        internal void ValidateSource(AssetTypeValueField original, ShaderConversionReport report) => HeadCameraProof.ValidateSource(original, report);
        internal void ValidateSelection(IReadOnlyList<int> programs)
        {
            if (programs == null || programs.Count != 2 || !Pairs.Any(pair => pair.VertexProgramIndex == programs[0] && pair.PixelProgramIndex == programs[1]))
                throw new System.IO.InvalidDataException("Retained-MONO capture selection is outside its exact complete source-linked family");
        }
    }

    internal sealed class PreparedMonoCapturePair
    {
        internal readonly int VertexProgramIndex, PixelProgramIndex;
        internal PreparedMonoCapturePair(int vertex, int pixel) { VertexProgramIndex = vertex; PixelProgramIndex = pixel; }
    }

    internal sealed class PreparedMonoCaptureOccurrence
    {
        internal readonly int Stage, Tier, SourceRecordIndex, ExecutionRecordIndex, OriginalProgramIndex, ProgramIndex;
        internal readonly uint GpuProgramType;
        internal readonly long SourceShaderRequirements;
        internal readonly string SourceRecordSha256, PrivateRecordSha256, OriginalProgramSha256, PrivateProgramSha256, DxbcSha256;
        internal readonly IReadOnlyList<string> SourceGlobalKeywords, SourceLocalKeywords, RequiredGlobalKeywords, RequiredLocalKeywords;
        internal readonly IReadOnlyList<int> PairedHeadProgramIndices, CaptureSamplerRegisters;
        internal readonly Original2021StagePlan SourcePlan;
        internal readonly StageConversionReport SourceValidation;
        internal readonly IReadOnlyList<OriginalSpsSourceBuffer> NativeGroups;
        internal readonly IReadOnlyList<RuntimeNativeBufferPlan> MaterialNativeGroups;
        internal readonly IReadOnlyList<OriginalSpsSourceTexture> Textures;
        internal readonly IReadOnlyList<OriginalSpsSourceSampler> InlineSamplers;
        internal readonly IReadOnlyList<PreparedMonoCaptureTexelSizeRequirement> CaptureTexelSizeRequirements;

        internal PreparedMonoCaptureOccurrence(PreparedMonoCameraAliasProof.CaptureMonoStage stage, string capture)
        {
            Stage = stage.Kind; Tier = stage.Tier; SourceRecordIndex = stage.SourceRecord; ExecutionRecordIndex = stage.ExecutionRecord;
            OriginalProgramIndex = stage.OriginalIndex; ProgramIndex = stage.PrivateIndex; GpuProgramType = stage.Program.ProgramType;
            SourceShaderRequirements = stage.Record["m_ShaderRequirements"].IsDummy ? 0 : stage.Record["m_ShaderRequirements"].AsLong;
            SourceRecordSha256 = Hash(stage.Record.WriteToByteArray(false)); PrivateRecordSha256 = Hash(stage.PrivateRecord.WriteToByteArray(false));
            OriginalProgramSha256 = Hash(stage.Program.Encode()); PrivateProgramSha256 = Hash(stage.PrivateProgram); DxbcSha256 = Hash(stage.Program.Dxbc);
            SourceGlobalKeywords = System.Array.AsReadOnly(stage.Global.ToArray()); SourceLocalKeywords = System.Array.AsReadOnly(stage.Local.ToArray());
            RequiredGlobalKeywords = System.Array.AsReadOnly(stage.Global.Concat(new[] { "ASSET_PIPELINE_COMPATIBILITY" }).ToArray());
            RequiredLocalKeywords = System.Array.AsReadOnly(stage.Local.ToArray());
            PairedHeadProgramIndices = System.Array.AsReadOnly(stage.Origins.Select(origin => origin.ProgramIndex).Distinct().OrderBy(index => index).ToArray());
            CaptureSamplerRegisters = System.Array.AsReadOnly(stage.CaptureSamplers.ToArray());
            SourcePlan = stage.Layout.Plan; SourceValidation = stage.Validation;
            NativeGroups = System.Array.AsReadOnly(stage.Layout.Buffers.ToArray());
            MaterialNativeGroups = System.Array.AsReadOnly(stage.MaterialBanks.ToArray());
            Textures = System.Array.AsReadOnly(stage.Layout.Textures.ToArray()); InlineSamplers = System.Array.AsReadOnly(stage.Layout.Samplers.ToArray());
            CaptureTexelSizeRequirements = System.Array.AsReadOnly(stage.Layout.Buffers.SelectMany(bank => bank.Layout.Members
                .Where(member => member.Parameter.Semantic == capture + "_TexelSize")
                .Select(member => new PreparedMonoCaptureTexelSizeRequirement(capture, bank.Register, bank.Layout, member.Parameter))).ToArray());
        }
        private static string Hash(byte[] bytes)
        { using (var hash = SHA256.Create()) return string.Concat(hash.ComputeHash(bytes).Select(value => value.ToString("x2", System.Globalization.CultureInfo.InvariantCulture))); }
    }

    internal sealed class PreparedMonoCaptureTexelSizeRequirement
    {
        internal readonly string TextureName;
        internal readonly int Register;
        internal readonly RuntimeNativeBufferPlan NativeGroup;
        internal readonly RuntimeBufferParameter Parameter;
        internal bool RuntimeAdmissionAllowed => false;
        internal PreparedMonoCaptureTexelSizeRequirement(string texture, int register, RuntimeNativeBufferPlan group, RuntimeBufferParameter field)
        { TextureName = texture; Register = register; NativeGroup = group; Parameter = field; }
    }
}
