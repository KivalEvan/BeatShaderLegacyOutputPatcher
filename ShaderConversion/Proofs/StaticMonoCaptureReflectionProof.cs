using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Source-bound native reflection requirements for an unchanged static-MONO capture continuation.</summary>
    /// <remarks>This preserves every original report obligation and program. It supplies no native values, SH/LPPV service or general runtime admission.</remarks>
    public sealed class StaticMonoCaptureReflectionProof
    {
        private const string BankName = "UnityReflectionProbes";
        private static readonly string[] CubeNames = { "unity_SpecCube0", "unity_SpecCube1" };
        private static readonly string[] Fields = {
            "unity_SpecCube0_BoxMax", "unity_SpecCube0_BoxMin", "unity_SpecCube0_ProbePosition", "unity_SpecCube0_HDR",
            "unity_SpecCube1_BoxMax", "unity_SpecCube1_BoxMin", "unity_SpecCube1_ProbePosition", "unity_SpecCube1_HDR" };
        internal readonly StaticMonoCaptureSourceAttestation Source;
        private readonly ShaderRuntimeRequirement[] services;
        private StaticMonoCaptureReflectionProof(StaticMonoCaptureSourceAttestation source, RuntimeNativeBufferPlan bank)
        {
            Source = source; SourcePassIndex = source.SourcePassIndex; SourceShaderSha256 = source.SourceShaderSha256;
            int pass = SourcePassIndex;
            services = new[] { new ShaderRuntimeRequirement("NativeReflectionProbeBuffer", BankName,
                "Exact static-MONO source bank retained by the independently owned stock camera RendererList; native delivery remains required.",
                0, pass, nativeBuffer: bank) }.Concat(CubeNames.Select(name =>
                    new ShaderRuntimeRequirement("NativeReflectionProbeTexture", name,
                        "Exact static-MONO source cube and executable sampler association; actual renderer-selected native delivery remains required.",
                        0, pass, nativeTexture: LegacyNativePerDrawProfiles.Texture(name, 4)))).ToArray();
        }
        /// <summary>Complete source-converted Shader tree identity, before any private capture projection.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>Original continuation pass index within the primary subshader.</summary>
        public int SourcePassIndex { get; }
        /// <summary>Always false. The original report and ordinary source-native gates remain unchanged.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Returns distinct native service descriptors; these never replace or remove original report requirements.</summary>
        public ShaderRuntimeRequirement[] CopyReflectionRequirements() => (ShaderRuntimeRequirement[])services.Clone();
        /// <summary>Requires the exact original report, complete unchanged requirement sequence and source Shader/pass identity.</summary>
        public void Validate(ShaderConversionReport sourceReport, string sourceShaderSha256, int sourcePass)
            => Source.Validate(sourceReport, sourceShaderSha256, sourcePass);

        /// <summary>Authenticates a complete static-MONO source family without changing its tree, reports or programs.</summary>
        /// <param name="converted">Borrowed exact source-converted Shader object.</param>
        /// <param name="sourceReport">Its original converter report, retaining source/appended DXBC associations.</param>
        /// <param name="version">Serialized member Unity version used by the established program table reader.</param>
        /// <param name="sourcePass">Original ordinary continuation index.</param>
        /// <returns>A typed native reflection service boundary, independent of SH, proxy volume, camera and draw ownership.</returns>
        public static StaticMonoCaptureReflectionProof Create(AssetTypeValueField converted, ShaderConversionReport sourceReport,
            string version, int sourcePass)
        {
            if (converted == null || sourceReport == null) throw new ArgumentNullException();
            try
            {
                var requirements = sourceReport.RuntimeRequirements;
                var bankRequirements = requirements.Where(value => value.Kind == "StaticMonoOriginalBuffer" && value.SubShaderIndex == 0
                    && value.PassIndex == sourcePass && value.BindingName == BankName).ToArray();
                Require(bankRequirements.Length != 0, "Static capture reflection has no complete original typed bank requirements.");
                foreach (var value in bankRequirements) RequireBank(value.NativeBuffer);
                Require(bankRequirements.All(value => value.NativeBuffer.LayoutId == bankRequirements[0].NativeBuffer.LayoutId),
                    "Static capture reflection source bank layouts differ across original occurrences.");
                var cubeRequirements = CubeNames.Select(name => requirements.Where(value => value.Kind == "StaticMonoOriginalResource"
                    && value.SubShaderIndex == 0 && value.PassIndex == sourcePass && value.BindingName == name).ToArray()).ToArray();
                int reflectedSources = 0;
                var source = StaticMonoCaptureSourceAttestation.Create(converted, sourceReport, version, sourcePass, evidence =>
                {
                    var record = evidence.OriginalRecord; var candidate = evidence.AddedRecord;
                    var envelope = evidence.OriginalProgram; var generatedEnvelope = evidence.AddedProgram;
                    var Name = evidence.Name; bool vertex = evidence.Occurrence.Stage == "Vertex";
                    var sourceBanks = Items(record, "m_ConstantBuffers").Where(group => Name(Number(group, "m_NameIndex")) == BankName).ToArray();
                    bool cubes = Items(record, "m_TextureParams").Any(texture => CubeNames.Contains(Name(Number(texture, "m_NameIndex"))));
                    Require(sourceBanks.Length <= 1 && (!vertex || sourceBanks.Length == 0 && !cubes),
                        "Static capture reflection needs a fragment-owned reflection family.");
                    if (sourceBanks.Length == 0)
                    {
                        Require(!cubes && !Items(candidate, "m_ConstantBuffers").Any(group => Name(Number(group, "m_NameIndex")) == BankName)
                            && !Items(candidate, "m_TextureParams").Any(texture => CubeNames.Contains(Name(Number(texture, "m_NameIndex")))),
                            "Static capture reflection added an unowned bank or cube to a source stage.");
                        return;
                    }
                    var layout = OriginalSpiPipelineSourceLayout.Read(record, Name, 0, false, false, false, envelope.Dxbc);
                    var generatedLayout = OriginalSpiPipelineSourceLayout.Read(candidate, Name, 0, true, false, false, generatedEnvelope.Dxbc);
                    var bank = layout.Buffers.Single(value => value.Layout.SourceBufferName == BankName);
                    var generatedBank = generatedLayout.Buffers.Single(value => value.Layout.SourceBufferName == BankName);
                    RequireBank(bank.Layout); RequireBank(generatedBank.Layout);
                    Require(bank.Register == generatedBank.Register && bank.Layout.LayoutId == bankRequirements[0].NativeBuffer.LayoutId
                        && bank.Layout.LayoutId == generatedBank.Layout.LayoutId,
                        "Static capture reflection changed the native source bank register or complete typed layout.");
                    foreach (string name in CubeNames)
                    {
                        var texture = layout.Textures.SingleOrDefault(value => value.BindingName == name);
                        var target = generatedLayout.Textures.SingleOrDefault(value => value.BindingName == name);
                        Require(texture != null && target != null && texture.UnityDimension == 4 && target.UnityDimension == 4
                            && texture.Register == target.Register && texture.SamplerRegister == target.SamplerRegister,
                            "Static capture reflection changed a native source cube declaration or sampler owner.");
                    }
                    var bindings = new Original2021StagePlan(layout.Plan.Stage, layout.Plan.Stereo, layout.Plan.Buffers,
                        layout.Plan.Textures, layout.Plan.Samplers, layout.Plan.StereoBuffer, layout.Plan.StereoBanks,
                        layout.Plan.BaseBuffer, layout.Plan.StructuredBufferRegister, layout.Plan.StructuredBufferByteStride);
                    CurrentUrpForwardAdapterProof.ReadReflectionSamplers(envelope.Dxbc, generatedEnvelope.Dxbc, bindings, layout.Textures, layout.Samplers);
                    reflectedSources++;
                });
                Require(reflectedSources == bankRequirements.Length && cubeRequirements.All(values => values.Length == reflectedSources),
                    "Static capture reflection does not cover every exact original source bank/resource requirement.");
                var nativeBank = LegacyNativePerDrawProfiles.PreserveReflection(LegacyNativePerDrawProfiles.Create(BankName, 128,
                    bankRequirements[0].NativeBuffer.Members.Select(member => member.Parameter)));
                return new StaticMonoCaptureReflectionProof(source, nativeBank);
            }
            catch (UnsupportedProgramException error) { throw new NotSupportedException(error.Message, error); }
            catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            catch (ShaderValidationException error) { throw new System.IO.InvalidDataException(error.Message, error); }
        }
        private static void RequireBank(RuntimeNativeBufferPlan bank)
        {
            Require(bank != null && bank.SourceBufferName == BankName && bank.ByteSize == 128 && bank.Members.Count == Fields.Length
                && Fields.Select((name, index) => bank.Members.Count(member => !member.IsMaterialProperty && member.Parameter.Semantic == name
                    && member.Parameter.ByteOffset == 16 * index && member.Parameter.ComponentCount == 4 && member.Parameter.MatrixRows == 0
                    && member.Parameter.ArrayCount == 0 && member.Parameter.NumericType == UnityShaderNumericType.Float32
                    && !string.IsNullOrEmpty(member.RequiredValue)) == 1).All(value => value),
                "Static capture reflection needs the complete unchanged native128/eight-vector source layout.");
        }
    }
}
