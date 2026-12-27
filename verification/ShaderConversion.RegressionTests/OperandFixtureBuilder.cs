using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using ShaderConversion.Core;

internal static class OperandFixtureBuilder
{
    private static readonly MethodInfo ComputeDxbcChecksum = typeof(D3D11ProgramRetargeter).Assembly
        .GetType("ShaderConversion.Core.DxbcChecksum", throwOnError: true)!
        .GetMethod("Compute", BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new MissingMethodException("ShaderConversion.Core.DxbcChecksum.Compute");

    internal static byte[] BuildProgram(int stage, IEnumerable<SignatureEntry> inputs,
        IEnumerable<SignatureEntry> outputs, IEnumerable<uint[]> instructionWords)
    {
        if (stage < 0 || stage > 2) throw new ArgumentOutOfRangeException(nameof(stage));
        if (inputs == null) throw new ArgumentNullException(nameof(inputs));
        if (outputs == null) throw new ArgumentNullException(nameof(outputs));
        if (instructionWords == null) throw new ArgumentNullException(nameof(instructionWords));

        var shaderWords = new List<uint> { checked((uint)(stage << 16) | 0x40u), 0 };
        foreach (var instruction in instructionWords)
        {
            if (instruction == null || instruction.Length == 0)
                throw new ArgumentException("Each instruction must contain its token word.", nameof(instructionWords));
            shaderWords.AddRange(instruction);
        }
        shaderWords[1] = checked((uint)shaderWords.Count);

        var shader = new byte[checked(shaderWords.Count * 4)];
        for (var i = 0; i < shaderWords.Count; i++) WriteUInt32(shader, i * 4, shaderWords[i]);

        return SerializeContainer(new[]
        {
            new Section("SHDR", shader),
            new Section("ISGN", BuildSignature(inputs)),
            new Section("OSGN", BuildSignature(outputs))
        });
    }

    internal static byte[] BuildSignature(IEnumerable<SignatureEntry> entries)
    {
        if (entries == null) throw new ArgumentNullException(nameof(entries));
        var values = entries.ToArray();
        var names = new byte[values.Length][];
        var namesLength = 0;
        for (var i = 0; i < values.Length; i++)
        {
            if (values[i] == null) throw new ArgumentException("A signature entry cannot be null.", nameof(entries));
            if (values[i].Mask < 1 || values[i].Mask > 15 || values[i].UsedMask < 0 || values[i].UsedMask > 15)
                throw new ArgumentOutOfRangeException(nameof(entries), "Signature masks must use component bits 0 through 3.");
            if (values[i].Semantic.Any(character => character < 32 || character > 126))
                throw new ArgumentException("Signature semantics must contain printable ASCII characters only.", nameof(entries));
            names[i] = Encoding.ASCII.GetBytes(values[i].Semantic + "\0");
            namesLength = checked(namesLength + names[i].Length);
        }

        var tableEnd = checked(8 + values.Length * 24);
        var data = new byte[checked(tableEnd + namesLength)];
        WriteUInt32(data, 0, checked((uint)values.Length));
        WriteUInt32(data, 4, 8);
        var nameOffset = tableEnd;
        for (var i = 0; i < values.Length; i++)
        {
            var entry = values[i];
            var cursor = 8 + i * 24;
            WriteUInt32(data, cursor, checked((uint)nameOffset));
            WriteUInt32(data, cursor + 4, entry.SemanticIndex);
            WriteUInt32(data, cursor + 8, entry.SystemValue);
            WriteUInt32(data, cursor + 12, entry.ComponentType);
            WriteUInt32(data, cursor + 16, entry.Register);
            data[cursor + 20] = checked((byte)entry.Mask);
            data[cursor + 21] = checked((byte)entry.UsedMask);
            Buffer.BlockCopy(names[i], 0, data, nameOffset, names[i].Length);
            nameOffset += names[i].Length;
        }
        return data;
    }

    internal static uint[] Instruction(int opcode, params uint[][] operands)
        => EncodeInstruction(checked((uint)opcode), operands, Array.Empty<uint>());

    internal static uint[] InstructionWithSuffix(uint opcodeAndControls, uint[] suffix, params uint[][] operands)
    {
        if (suffix == null) throw new ArgumentNullException(nameof(suffix));
        return EncodeInstruction(opcodeAndControls, operands, suffix);
    }

    internal static uint[] RegisterOperand(int kind, int componentMode, int selection, int components,
        params uint[] indices)
    {
        if (indices == null) throw new ArgumentNullException(nameof(indices));
        if (indices.Length > 2) throw new ArgumentOutOfRangeException(nameof(indices));
        var token = checked((uint)(componentMode | selection << 2 | components << 4 | kind << 12 | indices.Length << 20));
        return new[] { token }.Concat(indices).ToArray();
    }

    internal static uint[] InputDeclaration(int mask, uint index = 0)
        => Instruction(95, RegisterOperand(1, 2, 0, mask, index));

    internal static uint[] OutputDeclaration(int mask, uint index = 0)
        => Instruction(101, RegisterOperand(2, 2, 0, mask, index));

    internal static uint[] TemporaryDeclaration(uint count)
        => InstructionWithSuffix(104, new[] { count });

    internal static uint[] ResourceDeclaration(int dimension, uint index = 0)
        => InstructionWithSuffix(checked((uint)(88 | dimension << 11)), new[] { 0x5555u },
            RegisterOperand(7, 0, 0, 0, index));

    internal static uint[] SamplerDeclaration(uint index = 0)
        => Instruction(90, RegisterOperand(6, 0, 0, 0, index));

    internal static uint[] Destination(int mask, uint index)
        => RegisterOperand(0, 2, 0, mask, index);

    internal static uint[] OutputDestination(int mask, uint index)
        => RegisterOperand(2, 2, 0, mask, index);

    internal static uint[] NullDestination() => new[] { 13u << 12 };

    internal static uint[] InputSwizzle(uint index, int swizzle = 0xe4)
        => RegisterOperand(1, 2, 1, swizzle, index);

    internal static uint[] InputSelectOne(int component, uint index)
        => RegisterOperand(1, 2, 2, component, index);

    internal static uint[] ResourceOperand(uint index, bool declaration = false)
        => declaration
            ? RegisterOperand(7, 0, 0, 0, index)
            : RegisterOperand(7, 2, 1, 0xe4, index);

    internal static uint[] SamplerOperand(uint index)
        => RegisterOperand(6, 0, 0, 0, index);

    internal static uint[] ImmediateScalar(uint value) => new[] { 1u | 4u << 12, value };

    internal static uint[] ImmediateVector(uint x, uint y, uint z, uint w)
        => new[] { 2u | 4u << 12, x, y, z, w };

    private static uint[] EncodeInstruction(uint opcodeAndControls, IEnumerable<uint[]> operands, IEnumerable<uint> suffix)
    {
        var words = new List<uint> { opcodeAndControls };
        if (operands != null)
        {
            foreach (var operand in operands)
            {
                if (operand == null) throw new ArgumentException("An instruction operand cannot be null.", nameof(operands));
                words.AddRange(operand);
            }
        }
        words.AddRange(suffix);
        words[0] = (opcodeAndControls & 0x00ffffffu) | checked((uint)words.Count << 24);
        return words.ToArray();
    }

    private static byte[] SerializeContainer(IReadOnlyList<Section> sections)
    {
        var size = 32 + sections.Count * 4;
        foreach (var section in sections)
            size = checked(((size + 3) & ~3) + 8 + section.Data.Length);

        var data = new byte[size];
        WriteUInt32(data, 0, 0x43425844);
        WriteUInt32(data, 20, 1);
        WriteUInt32(data, 24, checked((uint)data.Length));
        WriteUInt32(data, 28, checked((uint)sections.Count));

        var cursor = 32 + sections.Count * 4;
        for (var i = 0; i < sections.Count; i++)
        {
            cursor = (cursor + 3) & ~3;
            WriteUInt32(data, 32 + i * 4, checked((uint)cursor));
            var section = sections[i];
            for (var j = 0; j < 4; j++) data[cursor + j] = checked((byte)section.Tag[j]);
            WriteUInt32(data, cursor + 4, checked((uint)section.Data.Length));
            Buffer.BlockCopy(section.Data, 0, data, cursor + 8, section.Data.Length);
            cursor += 8 + section.Data.Length;
        }

        // Reuse Core's format-specific checksum writer; tests still call Convert through its public API.
        var checksum = (uint[])(ComputeDxbcChecksum.Invoke(null, new object[] { data })
            ?? throw new InvalidOperationException("The DXBC checksum helper returned no result."));
        for (var i = 0; i < checksum.Length; i++) WriteUInt32(data, 4 + i * 4, checksum[i]);
        return data;
    }

    private static void WriteUInt32(byte[] destination, int offset, uint value)
    {
        destination[offset] = (byte)value;
        destination[offset + 1] = (byte)(value >> 8);
        destination[offset + 2] = (byte)(value >> 16);
        destination[offset + 3] = (byte)(value >> 24);
    }

    internal sealed class SignatureEntry
    {
        internal SignatureEntry(string semantic, uint semanticIndex, uint systemValue, uint componentType,
            uint register, int mask, int usedMask)
        {
            if (string.IsNullOrEmpty(semantic)) throw new ArgumentException("A signature semantic is required.", nameof(semantic));
            Semantic = semantic;
            SemanticIndex = semanticIndex;
            SystemValue = systemValue;
            ComponentType = componentType;
            Register = register;
            Mask = mask;
            UsedMask = usedMask;
        }

        internal string Semantic { get; }
        internal uint SemanticIndex { get; }
        internal uint SystemValue { get; }
        internal uint ComponentType { get; }
        internal uint Register { get; }
        internal int Mask { get; }
        internal int UsedMask { get; }
    }

    private sealed class Section
    {
        internal Section(string tag, byte[] data)
        {
            Tag = tag;
            Data = data;
        }

        internal string Tag { get; }
        internal byte[] Data { get; }
    }
}
