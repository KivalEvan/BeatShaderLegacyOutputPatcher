using System;
using System.Collections.Generic;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Synchronous graph requests may reuse intrinsic intervals across owner proofs.
    // Native fields, plans, source origins and acceptance verdicts never enter this cache.
    internal sealed class DxbcAddressRequestScope : IDisposable
    {
        [ThreadStatic] private static DxbcAddressRequestScope current;
        internal static DxbcAddressRequestScope Current => current;
        internal const long MaximumRetainedBytes = 32 * 1024 * 1024;
        private readonly DxbcAddressRequestScope previous;
        private readonly Dictionary<DxbcParsingScope.ByteKey, DxbcIntegerAddressAnalysis.ReadFacts> entries
            = new Dictionary<DxbcParsingScope.ByteKey, DxbcIntegerAddressAnalysis.ReadFacts>();
        private long retainedBytes;
        private bool disposed;

        private DxbcAddressRequestScope() { previous = current; current = this; }
        internal static DxbcAddressRequestScope Begin() => new DxbcAddressRequestScope();
        internal DxbcIntegerAddressAnalysis.ReadFacts Find(DxbcParsingScope.ByteKey key)
            => entries.TryGetValue(key, out var value) ? value : null;

        internal void Admit(DxbcParsingScope.ByteKey key, DxbcIntegerAddressAnalysis.ReadFacts facts)
        {
            if (entries.ContainsKey(key)) return;
            long bytes = 256 + DxbcParsingScope.ArrayBytes(key.Bytes.Length, 1) + facts.RetainedBytes;
            if (bytes > MaximumRetainedBytes - retainedBytes)
            { ConversionMeasurements.Add("dxbc.address-request.budget-bypasses"); return; }
            entries.Add(key.Snapshot(), facts);
            retainedBytes += bytes;
            ConversionMeasurements.Add("dxbc.address-request.admissions");
            ConversionMeasurements.Add("dxbc.address-request.admitted-estimated-bytes", bytes);
        }

        // Include decoded operand fields and the actual CFG as well as original words.
        // Even an internally transformed model cannot borrow a canonical model's facts.
        internal static DxbcParsingScope.ByteKey? Key(Shader shader, DxbcStructuredControlFlow flow)
        {
            long words = 3;
            int originalOffset = 2;
            foreach (var instruction in shader.Instructions)
            {
                RequireValid(instruction.Offset == originalOffset, "Integer address consumer offsets differ from the original token stream");
                originalOffset = checked(originalOffset + instruction.Words.Length);
                words += 4L + instruction.Words.Length;
                foreach (var operand in instruction.Operands) words += OperandWords(operand);
            }
            words++;
            foreach (var successors in flow.Successors) words += 1L + successors.Length;
            if (words > MaximumRetainedBytes / 4)
            { ConversionMeasurements.Add("dxbc.address-request.key-budget-bypasses"); return null; }
            var bytes = new byte[(int)words * 4]; int cursor = 0;
            Put(bytes, ref cursor, 1); // Analysis-key format, scoped to this process/build.
            Put(bytes, ref cursor, shader.Version);
            Put(bytes, ref cursor, (uint)shader.Instructions.Length);
            foreach (var instruction in shader.Instructions)
            {
                Put(bytes, ref cursor, (uint)instruction.Offset);
                Put(bytes, ref cursor, (uint)instruction.Opcode);
                Put(bytes, ref cursor, (uint)instruction.Words.Length);
                foreach (uint word in instruction.Words) Put(bytes, ref cursor, word);
                Put(bytes, ref cursor, (uint)instruction.Operands.Length);
                foreach (var operand in instruction.Operands) WriteOperand(bytes, ref cursor, operand);
            }
            Put(bytes, ref cursor, (uint)flow.Successors.Length);
            foreach (var successors in flow.Successors)
            {
                Put(bytes, ref cursor, (uint)successors.Length);
                foreach (int successor in successors) Put(bytes, ref cursor, (uint)successor);
            }
            return new DxbcParsingScope.ByteKey(bytes);
        }

        private static long OperandWords(Operand operand)
        {
            long words = 8L + operand.Literals.Length;
            foreach (var index in operand.Indices)
                words += 3L + (index.Relative == null ? 0 : OperandWords(index.Relative));
            return words;
        }

        private static void WriteOperand(byte[] bytes, ref int cursor, Operand operand)
        {
            Put(bytes, ref cursor, (uint)operand.Start); Put(bytes, ref cursor, (uint)operand.End);
            Put(bytes, ref cursor, (uint)operand.Kind); Put(bytes, ref cursor, (uint)operand.Selection);
            Put(bytes, ref cursor, (uint)operand.Components); Put(bytes, ref cursor, (uint)operand.Modifier);
            Put(bytes, ref cursor, (uint)operand.Literals.Length);
            foreach (uint value in operand.Literals) Put(bytes, ref cursor, value);
            Put(bytes, ref cursor, (uint)operand.Indices.Length);
            foreach (var index in operand.Indices)
            {
                Put(bytes, ref cursor, index.Immediate);
                Put(bytes, ref cursor, (uint)index.WordOffset); Put(bytes, ref cursor, index.Relative == null ? 0u : 1u);
                if (index.Relative != null) WriteOperand(bytes, ref cursor, index.Relative);
            }
        }

        private static void Put(byte[] bytes, ref int cursor, uint value)
        { WriteUInt32(bytes, cursor, value); cursor += 4; }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            entries.Clear();
            ConversionMeasurements.Add("dxbc.address-request.released-estimated-bytes", retainedBytes);
            retainedBytes = 0;
            current = previous;
        }
    }
}
