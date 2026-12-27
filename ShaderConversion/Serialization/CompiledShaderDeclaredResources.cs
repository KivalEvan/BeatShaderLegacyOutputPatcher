using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ShaderConversion.Core;

namespace ShaderConversion
{
    internal enum CompiledShaderStage { Fragment, Vertex }
    internal enum CompiledShaderResourceKind { ConstantBuffer, Texture, Sampler }
    internal sealed class CompiledShaderResourceDeclaration
    {
        internal readonly CompiledShaderResourceKind Kind;
        internal readonly int Register;
        internal CompiledShaderResourceDeclaration(CompiledShaderResourceKind kind, int register)
        { Kind = kind; Register = register; }
    }
    internal sealed class CompiledShaderDeclaredResources
    {
        private enum UnsupportedDeclaration
        {
            TypedUav = 156, RawUav = 157, StructuredUav = 158,
            RawThreadGroupMemory = 159, StructuredThreadGroupMemory = 160, RawSrv = 161, StructuredSrv = 162
        }
        internal readonly CompiledShaderStage Stage;
        internal readonly IReadOnlyList<CompiledShaderResourceDeclaration> Resources;
        private CompiledShaderDeclaredResources(CompiledShaderStage stage, List<CompiledShaderResourceDeclaration> resources)
        { Stage = stage; Resources = resources.AsReadOnly(); }

        // Uses Core's complete validator and decoder; this is a declaration inventory,
        // not instruction-use analysis or another token parser.
        internal static CompiledShaderDeclaredResources Read(byte[] dxbc)
        {
            var validation = D3D11ProgramValidator.Validate(dxbc);
            Need(validation.Success, "Unsupported compiled program: " + string.Join("; ", validation.Diagnostics));
            var code = DxbcFormat.ParseContainer(dxbc).Single(section => section.Tag == "SHDR" || section.Tag == "SHEX");
            var shader = DxbcFormat.DecodeShader(code.Data);
            uint stage = shader.Version >> 16;
            Need(stage <= 1, "Declared-resource inventory requires a vertex or fragment program.");
            var resources = new List<CompiledShaderResourceDeclaration>();
            foreach (var instruction in shader.Instructions)
            {
                Need(!Enum.IsDefined(typeof(UnsupportedDeclaration), instruction.Opcode), "Unsupported compiled resource declaration.");
                int operandKind = instruction.Opcode == 89 ? DxbcFormat.Cb
                    : instruction.Opcode == 88 ? DxbcFormat.Resource : instruction.Opcode == 90 ? DxbcFormat.Sampler : -1;
                if (operandKind < 0) continue;
                var operand = instruction.Operands.First();
                Need(operand.Kind == operandKind && operand.Indices.Length == (operandKind == DxbcFormat.Cb ? 2 : 1)
                    && operand.Indices[0].Relative == null, "Unsupported compiled binding register/indexing.");
                int dimension = operandKind == DxbcFormat.Resource ? (int)(instruction.Words[0] >> 11 & 31) : 0;
                Need(operandKind != DxbcFormat.Resource || dimension >= 2 && dimension <= 10,
                    "Compiled buffer/unknown resource cannot be reported as a texture.");
                var kind = operandKind == DxbcFormat.Cb ? CompiledShaderResourceKind.ConstantBuffer
                    : operandKind == DxbcFormat.Resource ? CompiledShaderResourceKind.Texture : CompiledShaderResourceKind.Sampler;
                resources.Add(new CompiledShaderResourceDeclaration(kind, checked((int)operand.Indices[0].Immediate)));
            }
            return new CompiledShaderDeclaredResources((CompiledShaderStage)stage, resources);
        }
        private static void Need(bool condition, string reason) { if (!condition) throw new InvalidDataException(reason); }
    }
}
