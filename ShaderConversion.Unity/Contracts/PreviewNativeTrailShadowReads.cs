using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        // Every available selected executable must read only the proved fields.
        // Relative stereo rows are limited to the existing InstanceID&1 eye recipe;
        // this does not supply an eye, matrix, padding word or other input.
        private static bool NativeTrailShadowReads(AssetTypeValueField tree, AssetsFileInstance assets,
            PreviewNativeVariantSelectionReceipt receipt, PreviewMonoShaderContract contract)
        {
            var programs = ReadCaptureVariantPrograms(tree, assets);
            var pass = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[0];
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            foreach (var stage in receipt.Stages)
            foreach (int index in stage.ProgramIndices)
            {
                var records = Items(Get(pass, stage.Stage), "m_SubPrograms").Where(record => Number(record, "m_BlobIndex") == index).ToArray();
                if (records.Length != 1) return false;
                var record = records[0];
                var dxbc = ShaderMetadataAccess.ParseProgram(programs[index]).Dxbc;
                if (!NativeProgramInputsAreOwned(dxbc, record, names, contract, out _)) return false;
            }
            return true;
        }

        private static bool NativeTrailStereoReads(byte[] dxbc, int slot, int[] allowed)
            => NativeBoundedStereoReads(dxbc, slot, allowed, fragmentLayer: false);

        private static bool NativeFragmentStereoReads(byte[] dxbc, int slot, int[] allowed)
            => NativeBoundedStereoReads(dxbc, slot, allowed, fragmentLayer: true);

        private static bool NativeBoundedStereoReads(byte[] dxbc, int slot, int[] allowed, bool fragmentLayer)
        {
            var core = typeof(Core.D3D11ProgramValidator).Assembly;
            if (!Core.D3D11ProgramValidator.Validate(dxbc).Success) return false;
            object[] Rows(object value) => ((IEnumerable)value).Cast<object>().ToArray();
            int N(object value, string name) => Convert.ToInt32(ProofMember(value, name));
            var sections = Rows(InvokeProof(core.GetType("ShaderConversion.Core.DxbcFormat", true), "ParseContainer", dxbc));
            var code = sections.Single(section => (string)ProofMember(section, "Tag") == "SHDR" || (string)ProofMember(section, "Tag") == "SHEX");
            var shader = InvokeProof(core.GetType("ShaderConversion.Core.DxbcFormat", true), "DecodeShader", ProofMember(code, "Data"));
            var flow = core.GetType("ShaderConversion.Core.DxbcStructuredControlFlow", true);
            var instructions = Rows(ProofMember(shader, "Instructions"));
            var inputs = Rows(InvokeProof(core.GetType("ShaderConversion.Core.DxbcFormat", true), "DecodeSignature",
                ProofMember(sections.Single(section => (string)ProofMember(section, "Tag") == "ISGN"), "Data")));
            var eyeInputs = fragmentLayer
                ? inputs.Where(input => N(input, "SystemValue") == 4 && N(input, "ComponentType") == 1 && N(input, "Mask") == 1
                    && N(input, "UsedMask") == 1 && N(input, "SemanticIndex") == 0
                    && string.Equals((string)ProofMember(input, "Name"), "SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase)).ToArray()
                : inputs.Where(input => N(input, "SystemValue") == 8 && N(input, "ComponentType") == 1 && N(input, "Mask") == 1).ToArray();
            if (eyeInputs.Length != 1) return false;
            int eyeRegister = N(eyeInputs[0], "Register");
            bool Scalar(object operand, int kind) => N(operand, "Kind") == kind && N(operand, "Modifier") == 0
                && N(operand, "Selection") == 2 && Rows(ProofMember(operand, "Indices")).All(index => ProofMember(index, "Relative") == null);
            bool Immediate(object operand, int value) => N(operand, "Kind") == 4 && N(operand, "Modifier") == 0
                && Rows(ProofMember(operand, "Literals")).Length == 1 && Convert.ToUInt32(Rows(ProofMember(operand, "Literals"))[0]) == value;
            int[] EyeValues(object operand, int before, int depth)
            {
                if (depth > 8) return null;
                // Only the linked fragment rasterizer layer is an authorized direct
                // 0/1 input. The legacy vertex route still requires InstanceID & 1.
                if (fragmentLayer && Scalar(operand, 1) && N(operand, "Components") == 0)
                {
                    var indices = Rows(ProofMember(operand, "Indices"));
                    if (indices.Length == 1 && N(indices[0], "Immediate") == eyeRegister) return new[] { 0, 1 };
                }
                if (!Scalar(operand, 0)) return null;
                int register = N(Rows(ProofMember(operand, "Indices"))[0], "Immediate"), lane = N(operand, "Components");
                for (int i = before - 1; i >= 0; i--)
                {
                    int opcode = N(instructions[i], "Opcode");
                    if ((bool)InvokeProof(core.GetType("ShaderConversion.Core.DxbcFormat", true), "IsDeclaration", opcode)) continue;
                    // Both stages may interleave unrelated math with the eye calculation.
                    // Stop at control flow or any destination we cannot prove disjoint.
                    int count = Convert.ToInt32(InvokeProof(flow, "DestinationCount", opcode));
                    if (count < 1 || count > 2) return null;
                    var operands = Rows(ProofMember(instructions[i], "Operands"));
                    if (operands.Length < count) return null;
                    bool writesTracked = false;
                    for (int d = 0; d < count; d++)
                    {
                        var destination = operands[d];
                        int kind = N(destination, "Kind");
                        if (kind == 2 || kind == 13) continue; // Output and null are separate register files.
                        if (kind != 0 || N(destination, "Selection") != 0 || N(destination, "Modifier") != 0) return null;
                        var indices = Rows(ProofMember(destination, "Indices"));
                        if (indices.Length != 1 || ProofMember(indices[0], "Relative") != null) return null;
                        if (N(indices[0], "Immediate") == register && (N(destination, "Components") & (1 << lane)) != 0)
                            writesTracked = true;
                    }
                    if (!writesTracked) continue;
                    // Only an unmodified single-output eye recipe may define the tracked lane.
                    if (count != 1 || opcode != 1 && opcode != 41 && opcode != 54
                        || (((uint[])ProofMember(instructions[i], "Words"))[0] & 0x2000) != 0) return null;
                    if (opcode == 1 && Scalar(operands[1], 1) && N(operands[1], "Components") == 0
                        && N(Rows(ProofMember(operands[1], "Indices"))[0], "Immediate") == eyeRegister && Immediate(operands[2], 1))
                        return new[] { 0, 1 };
                    if (opcode == 41 && Immediate(operands[2], 2))
                    {
                        var source = EyeValues(operands[1], i, depth + 1);
                        return source == null ? null : source.Select(value => value << 2).ToArray();
                    }
                    return opcode == 54 ? EyeValues(operands[1], i, depth + 1) : null;
                }
                return null;
            }
            IEnumerable<object> Walk(object operand)
            {
                yield return operand;
                foreach (var index in Rows(ProofMember(operand, "Indices")))
                    if (ProofMember(index, "Relative") is object relative) foreach (var nested in Walk(relative)) yield return nested;
            }
            for (int i = 0; i < instructions.Length; i++)
            {
                int opcode = N(instructions[i], "Opcode");
                if ((bool)InvokeProof(core.GetType("ShaderConversion.Core.DxbcFormat", true), "IsDeclaration", opcode)) continue;
                foreach (var operand in Rows(ProofMember(instructions[i], "Operands")).SelectMany(Walk).Where(operand => N(operand, "Kind") == 8))
                {
                    var indices = Rows(ProofMember(operand, "Indices"));
                    if (indices.Length != 2 || ProofMember(indices[0], "Relative") != null) return false;
                    if (N(indices[0], "Immediate") != slot) continue;
                    int[] relative = ProofMember(indices[1], "Relative") is object address ? EyeValues(address, i, 0) : new[] { 0 };
                    if (relative == null) return false;
                    int selection = N(operand, "Selection"), components = N(operand, "Components"), mask = selection == 0 ? components : selection == 2 ? 1 << components : 0;
                    if (selection == 1) for (int lane = 0; lane < 4; lane++) mask |= 1 << ((components >> (lane * 2)) & 3);
                    foreach (int offset in relative)
                    {
                        int row = N(indices[1], "Immediate") + offset;
                        if (row < 0 || row >= allowed.Length || (mask & ~allowed[row]) != 0) return false;
                    }
                }
            }
            return true;
        }
    }
}
