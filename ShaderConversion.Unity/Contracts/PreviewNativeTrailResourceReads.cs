using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        // The envelope proves metadata agreement, not that the executable uses
        // only those resources. Join every compiled declaration and operand to
        // this stage's exact authored texture metadata before proving no demand.
        private static bool NativeTrailResourceReads(byte[] dxbc, AssetTypeValueField record,
            Dictionary<long, string> names, PreviewMonoShaderContract contract)
            => NativeProgramResourceReads(dxbc, record, names, contract, false);

        private static bool NativeProgramResourceReads(byte[] dxbc, AssetTypeValueField record,
            Dictionary<long, string> names, PreviewMonoShaderContract contract, bool closedInputs)
        {
            if (!Core.D3D11ProgramValidator.Validate(dxbc).Success
                || Items(record, "m_BufferParams").Count != 0 || Items(record, "m_UAVParams").Count != 0) return false;
            var resources = new Dictionary<int, int>(); var samplers = new HashSet<int>();
            var textureNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var metadata in Items(record, "m_TextureParams"))
            {
                string name = Name(metadata, names); int slot = Number(metadata, "m_Index"), dimension = Number(metadata, "m_Dim");
                int sampler = Number(metadata, "m_SamplerIndex");
                var inputs = contract.Textures.Where(input => input.Name == name && input.Dimension == dimension).ToArray();
                if (!textureNames.Add(name) || resources.ContainsKey(slot) || slot < 0 || slot >= 128
                    || inputs.Length != 1 || inputs[0].OptionalNativeGlobal || sampler < -1 || sampler >= 16
                    || (bool)InvokeProof(typeof(ShaderSerializationSchema), "MultisampledTexture", metadata)) return false;
                int compiledDimension = dimension == 2 ? 3 : dimension == 3 ? 5 : dimension == 4 ? 6 : dimension == 5 ? 8 : -1;
                if (compiledDimension < 0) return false;
                resources.Add(slot, compiledDimension);
                if (sampler >= 0) samplers.Add(sampler);
            }
            var inlineSamplers = new HashSet<int>();
            foreach (var metadata in Items(record, "m_Samplers"))
            {
                int slot = Number(metadata, "bindPoint");
                if (slot < 0 || slot >= 16 || !inlineSamplers.Add(slot)) return false;
                samplers.Add(slot);
            }
            var format = typeof(Core.D3D11ProgramValidator).Assembly.GetType("ShaderConversion.Core.DxbcFormat", true);
            object[] Rows(object value) => ((IEnumerable)value).Cast<object>().ToArray();
            int N(object value, string name) => Convert.ToInt32(ProofMember(value, name));
            var sections = Rows(InvokeProof(format, "ParseContainer", dxbc));
            var code = sections.Single(section => (string)ProofMember(section, "Tag") == "SHDR" || (string)ProofMember(section, "Tag") == "SHEX");
            var shader = InvokeProof(format, "DecodeShader", ProofMember(code, "Data"));
            var instructions = Rows(ProofMember(shader, "Instructions"));
            var declaredResources = new HashSet<int>(); var declaredSamplers = new HashSet<int>();
            bool Direct(object operand, int kind, out int slot)
            {
                var indices = Rows(ProofMember(operand, "Indices")); slot = -1;
                if (N(operand, "Kind") != kind || N(operand, "Modifier") != 0 || indices.Length != 1
                    || ProofMember(indices[0], "Relative") != null) return false;
                slot = N(indices[0], "Immediate"); return true;
            }
            IEnumerable<object> Walk(object operand)
            {
                yield return operand;
                foreach (var index in Rows(ProofMember(operand, "Indices")))
                    if (ProofMember(index, "Relative") is object relative) foreach (var nested in Walk(relative)) yield return nested;
            }
            foreach (var instruction in instructions)
            {
                int opcode = N(instruction, "Opcode"); var operands = Rows(ProofMember(instruction, "Operands"));
                bool declaration = (bool)InvokeProof(format, "IsDeclaration", opcode);
                if (opcode == 88)
                {
                    var words = (uint[])ProofMember(instruction, "Words"); var suffix = (uint[])ProofMember(instruction, "Suffix");
                    if (operands.Length != 1 || !Direct(operands[0], 7, out int slot) || !declaredResources.Add(slot)
                        || !resources.TryGetValue(slot, out int dimension) || (int)(words[0] >> 11 & 31) != dimension
                        || suffix.Length != 1 || suffix[0] != 0x5555) return false;
                }
                else if (opcode == 90)
                {
                    var words = (uint[])ProofMember(instruction, "Words");
                    if (operands.Length != 1 || !Direct(operands[0], 6, out int slot) || !declaredSamplers.Add(slot)
                        || !samplers.Contains(slot) || (words[0] >> 11 & 15) != 0) return false;
                }
                foreach (var operand in operands.SelectMany(Walk))
                {
                    int kind = N(operand, "Kind");
                    // A metadata-empty UAV/shared-memory operand is still an unowned input.
                    if (closedInputs && (kind == 30 || kind == 31)) return false;
                    if (kind != 6 && kind != 7) continue;
                    if (!Direct(operand, kind, out int slot) || (kind == 7 ? !resources.ContainsKey(slot) : !samplers.Contains(slot))) return false;
                    if (declaration && opcode != (kind == 7 ? 88 : 90)) return false;
                    if (!declaration && !(kind == 7 ? declaredResources : declaredSamplers).Contains(slot)) return false;
                }
            }
            return declaredResources.SetEquals(resources.Keys) && declaredSamplers.SetEquals(samplers);
        }
    }
}
