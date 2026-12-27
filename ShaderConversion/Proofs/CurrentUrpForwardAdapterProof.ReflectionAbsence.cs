using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.Core.DxbcFormat;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public sealed partial class CurrentUrpForwardAdapterProof
    {
        private ReflectionAbsenceProof reflectionAbsence;

        /// <summary>The complete selected source and derivative have no native reflection bank or cube inputs.</summary>
        /// <remarks>Other authored textures and current camera, lighting and renderer ownership remain required.</remarks>
        public bool HasNoReflectionInputs => reflectionAbsence?.Owns(this) == true;

        private sealed class ReflectionAbsenceProof
        {
            private readonly CurrentUrpForwardAdapterProof owner;
            private readonly string source, derivative;
            private readonly int pass;

            internal ReflectionAbsenceProof(CurrentUrpForwardAdapterProof owner)
            {
                this.owner = owner; source = owner.SourceShaderSha256;
                derivative = owner.AdaptedShaderSha256; pass = owner.PassIndex;
            }

            internal bool Owns(CurrentUrpForwardAdapterProof candidate)
                => ReferenceEquals(owner, candidate) && source == candidate.SourceShaderSha256
                    && derivative == candidate.AdaptedShaderSha256 && pass == candidate.PassIndex;
        }

        private static bool ReflectionName(string name)
            => name == "UnityReflectionProbes" || name.StartsWith("unity_SpecCube", StringComparison.Ordinal);

        private void PrepareReflectionAbsence(AssetTypeValueField original, AssetTypeValueField adapted)
        {
            var sources = report.RuntimeRequirements.Where(requirement => requirement.SubShaderIndex == 0
                && requirement.PassIndex == PassIndex && requirement.OriginalSpiSource?.Plan.Stage == 0
                && associations.ContainsKey(Tuple.Create(0, requirement.OriginalSpiSource.OriginalProgramIndex)))
                .Select(requirement => requirement.OriginalSpiSource).ToArray();
            ShaderFields.Require(sources.Length != 0 && sources.Length == pixels.Length,
                "Current forward reflection demand lacks its complete selected pixel association");
            if (sources.Any(source => source.Buffers.Any(bank => ReflectionName(bank.Layout.SourceBufferName)
                    || bank.Layout.Members.Any(member => ReflectionName(member.Parameter.Semantic)))
                || source.Textures.Any(texture => ReflectionName(texture.BindingName)))) return;

            var sourcePrograms = ShaderProgramLayout.Read(original, ShaderSerializationSchema.Read(original).EntrySize, version, true).TargetPrograms;
            var adaptedPrograms = ShaderProgramLayout.Read(adapted, ShaderSerializationSchema.Read(adapted).EntrySize, version, true).TargetPrograms;
            foreach (var source in sources)
            {
                VerifyReflectionAbsence(original, sourcePrograms, source.OriginalProgramIndex, source.Plan);
                VerifyReflectionAbsence(adapted, adaptedPrograms, GetAdaptedProgramIndex(0, source.OriginalProgramIndex), source.Plan);
            }
            reflectionAbsence = new ReflectionAbsenceProof(this);
        }

        private void VerifyReflectionAbsence(AssetTypeValueField tree, IReadOnlyList<byte[]> programs, int index,
            Original2021StagePlan sourcePlan)
        {
            var pass = Items(Items(Field(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[PassIndex];
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
            string Name(long id) => names[id];
            var record = Items(Field(pass, "progFragment"), "m_SubPrograms").Single(item => Number(item, "m_BlobIndex") == index);
            void CheckNames(AssetTypeValueField field)
            {
                if (field.FieldName == "m_NameIndex")
                    ShaderFields.Require(!ReflectionName(Name(Number(field))), "Current forward has residual reflection field/resource metadata");
                foreach (var child in field.Children) CheckNames(child);
            }
            CheckNames(record);
            var program = UnityProgram.Parse(programs[index]);
            RequirePreserved(UnityBindings.Rewrite(program, record, Name, new BufferBindingEdit[0], new HashSet<string>())
                .SequenceEqual(program.Bindings), "Current forward reflection absence lost exact native metadata/envelope bindings");
            var groups = Items(record, "m_ConstantBuffers");
            var buffers = Items(record, "m_ConstantBufferBindings").ToDictionary(binding => Number(binding, "m_Index"),
                binding => groups.Single(group => Number(group, "m_NameIndex") == Number(binding, "m_NameIndex")));
            var expectedTextures = sourcePlan.Textures.ToDictionary(texture => (uint)texture.Register, texture => texture.Dimension);
            var expectedSamplers = new HashSet<uint>(sourcePlan.Samplers.Select(slot => (uint)slot));
            var declaredBuffers = new HashSet<uint>();
            var declaredTextures = new HashSet<uint>(); var declaredSamplers = new HashSet<uint>();
            var code = DxbcOriginalPipelineFormat.Parse(program.Dxbc, 0).Shader.Instructions;
            foreach (var instruction in code.Where(instruction => IsDeclaration(instruction.Opcode)))
            {
                if (instruction.Opcode == DclCb)
                {
                    var operand = instruction.Operands.Single();
                    ShaderFields.Require(operand.Kind == Cb && operand.Indices.Length == 2 && operand.Indices.All(value => value.Relative == null)
                        && buffers.TryGetValue(operand.Indices[0].Immediate, out var group)
                        && operand.Indices[1].Immediate > 0 && (long)operand.Indices[1].Immediate * 16 <= Number(group, "m_Size")
                        && declaredBuffers.Add(operand.Indices[0].Immediate),
                        "Current forward reflection absence has an unowned constant-buffer declaration");
                }
                else if (instruction.Opcode == 88 || instruction.Opcode == 90)
                {
                    bool texture = instruction.Opcode == 88;
                    var operand = instruction.Operands.Single();
                    ShaderFields.Require(IsRegister(operand, texture ? Resource : Sampler) && operand.Modifier == 0,
                        "Current forward reflection absence has an indirect resource declaration");
                    uint slot = operand.Indices[0].Immediate;
                    ShaderFields.Require(texture ? expectedTextures.TryGetValue(slot, out int dimension)
                            && dimension == (int)(instruction.Words[0] >> 11 & 31) && declaredTextures.Add(slot)
                        : expectedSamplers.Contains(slot) && declaredSamplers.Add(slot),
                        "Current forward reflection absence changes complete texture/sampler declarations");
                }
            }
            ShaderFields.Require(declaredTextures.SetEquals(expectedTextures.Keys) && declaredSamplers.SetEquals(expectedSamplers),
                "Current forward reflection absence omits a declared texture or sampler");
            foreach (var operand in code.Where(instruction => !IsDeclaration(instruction.Opcode))
                .SelectMany(instruction => instruction.Operands).SelectMany(operand => operand.Walk()))
            {
                if (operand.Kind == Cb || operand.Kind == Resource || operand.Kind == Sampler)
                    ShaderFields.Require(operand.Indices.Length == (operand.Kind == Cb ? 2 : 1) && operand.Indices[0].Relative == null
                        && (operand.Kind == Cb ? declaredBuffers : operand.Kind == Resource ? declaredTextures : declaredSamplers)
                            .Contains(operand.Indices[0].Immediate),
                        "Current forward reflection absence has an undeclared or indirect native input");
            }
        }
    }
}
