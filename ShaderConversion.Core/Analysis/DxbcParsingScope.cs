using System;
using System.Collections.Generic;

namespace ShaderConversion.Core
{
    // Decoded snapshots stay owner-local. Intrinsic address intervals may also live
    // in the bounded synchronous request cache; native approvals never do.
    internal sealed class DxbcParsingScope : IDisposable
    {
        internal const long MaximumRetainedBytes = 16 * 1024 * 1024;
        [ThreadStatic] private static DxbcParsingScope current;
        internal static DxbcParsingScope Current => current?.borrowedShadersOnly == false ? current : null;
        internal static DxbcParsingScope CurrentForShaderBorrow => current;
        private readonly DxbcParsingScope previous;
        private readonly bool borrowedShadersOnly;
        private readonly Dictionary<ByteKey, Facts> entries = new Dictionary<ByteKey, Facts>();
        private long retainedBytes;
        private bool disposed;

        internal sealed class Facts
        {
            internal int Order;
            internal DxbcFormat.Section[] Sections;
            internal DxbcFormat.Shader Shader;
            internal DxbcFormat.SignatureElement[] Signature;
            internal DxbcIntegerAddressAnalysis.ReadFacts IntegerAddressReads;
            internal CachedStageConversion Conversions;
            internal Dictionary<Original2021PlanKey, StageConversionReport> Original2021Preservations;
            internal Dictionary<Original2021PlanKey, D3D11Original2021Source.LinkSource> Original2021LinkSources;
            internal bool Checksum;
            internal bool StructurallyValid;
        }

        // Plans and every nested descriptor are immutable constructor snapshots.
        // Keep the complete ordered value identity; the hash only selects a bucket.
        internal readonly struct Original2021PlanKey : IEquatable<Original2021PlanKey>
        {
            private readonly Original2021StagePlan plan;
            private readonly int hash;
            internal Original2021PlanKey(Original2021StagePlan plan)
            {
                this.plan = plan ?? throw new ArgumentNullException(nameof(plan));
                int value = 17;
                void Add(int item) { value = unchecked(value * 31 + item); }
                Add(plan.Stage); Add(plan.Stereo ? 1 : 0); Add(plan.StereoBuffer ?? -1); Add(plan.BaseBuffer ?? -1);
                Add(plan.StructuredBufferRegister ?? -1); Add(plan.StructuredBufferByteStride); Add(plan.Buffers.Count);
                foreach (var buffer in plan.Buffers)
                {
                    Add(buffer.Register); Add(buffer.Rows); Add(buffer.ElementStrideRows); Add(buffer.PreserveOriginalView ? 1 : 0);
                    Add(buffer.ReadableMasks.Count);
                    for (int i = 0; i < buffer.ReadableMasks.Count; i++) Add(buffer.ReadableMasks[i]);
                }
                Add(plan.Textures.Count);
                foreach (var texture in plan.Textures) { Add(texture.Register); Add(texture.Dimension); Add(texture.StereoArray ? 1 : 0); }
                Add(plan.Samplers.Count); foreach (int sampler in plan.Samplers) Add(sampler);
                Add(plan.StereoBanks.Count);
                foreach (var bank in plan.StereoBanks)
                { Add(bank.SourceRow); Add(bank.RowCount); Add(bank.TargetRow); Add(bank.IdentityScaleOffset ? 1 : 0); }
                hash = value;
            }
            public override int GetHashCode() => hash;
            public override bool Equals(object obj) => obj is Original2021PlanKey other && Equals(other);
            public bool Equals(Original2021PlanKey other)
            {
                if (hash != other.hash) return false;
                var right = other.plan;
                if (ReferenceEquals(plan, right)) return true;
                if (plan == null || right == null || plan.Stage != right.Stage || plan.Stereo != right.Stereo
                    || plan.StereoBuffer != right.StereoBuffer || plan.BaseBuffer != right.BaseBuffer
                    || plan.StructuredBufferRegister != right.StructuredBufferRegister || plan.StructuredBufferByteStride != right.StructuredBufferByteStride
                    || plan.Buffers.Count != right.Buffers.Count || plan.Textures.Count != right.Textures.Count
                    || plan.Samplers.Count != right.Samplers.Count || plan.StereoBanks.Count != right.StereoBanks.Count) return false;
                for (int i = 0; i < plan.Buffers.Count; i++)
                {
                    var a = plan.Buffers[i]; var b = right.Buffers[i];
                    if (a.Register != b.Register || a.Rows != b.Rows || a.ElementStrideRows != b.ElementStrideRows
                        || a.PreserveOriginalView != b.PreserveOriginalView || a.ReadableMasks.Count != b.ReadableMasks.Count) return false;
                    for (int row = 0; row < a.ReadableMasks.Count; row++) if (a.ReadableMasks[row] != b.ReadableMasks[row]) return false;
                }
                for (int i = 0; i < plan.Textures.Count; i++)
                {
                    var a = plan.Textures[i]; var b = right.Textures[i];
                    if (a.Register != b.Register || a.Dimension != b.Dimension || a.StereoArray != b.StereoArray) return false;
                }
                for (int i = 0; i < plan.Samplers.Count; i++) if (plan.Samplers[i] != right.Samplers[i]) return false;
                for (int i = 0; i < plan.StereoBanks.Count; i++)
                {
                    var a = plan.StereoBanks[i]; var b = right.StereoBanks[i];
                    if (a.SourceRow != b.SourceRow || a.RowCount != b.RowCount || a.TargetRow != b.TargetRow
                        || a.IdentityScaleOffset != b.IdentityScaleOffset) return false;
                }
                return true;
            }
        }

        internal readonly struct ByteKey : IEquatable<ByteKey>
        {
            internal readonly byte[] Bytes;
            private readonly int hash;
            internal ByteKey(byte[] bytes)
            {
                Bytes = bytes;
                unchecked
                {
                    uint value = 2166136261;
                    var cursor = 0;
                    for (; cursor <= bytes.Length - 4; cursor += 4)
                        value = (value ^ DxbcFormat.ReadUInt32(bytes, cursor)) * 16777619;
                    for (; cursor < bytes.Length; cursor++) value = (value ^ bytes[cursor]) * 16777619;
                    hash = (int)value;
                }
            }
            private ByteKey(byte[] bytes, int hash) { Bytes = bytes; this.hash = hash; }
            internal ByteKey Snapshot() => new ByteKey((byte[])Bytes.Clone(), hash);
            public override int GetHashCode() => hash;
            public override bool Equals(object obj) => obj is ByteKey other && Equals(other);
            public bool Equals(ByteKey other)
            {
                if (hash != other.hash || Bytes.Length != other.Bytes.Length) return false;
                var cursor = 0;
                for (; cursor <= Bytes.Length - 8; cursor += 8)
                    if (BitConverter.ToUInt64(Bytes, cursor) != BitConverter.ToUInt64(other.Bytes, cursor)) return false;
                for (; cursor < Bytes.Length; cursor++) if (Bytes[cursor] != other.Bytes[cursor]) return false;
                return true;
            }
        }

        private DxbcParsingScope(bool borrowedShadersOnly = false)
        {
            this.borrowedShadersOnly = borrowedShadersOnly;
            previous = current;
            current = this;
            ConversionMeasurements.Add("dxbc.cache.scopes");
        }

        internal static DxbcParsingScope Begin() => new DxbcParsingScope();
        internal static DxbcParsingScope BeginBorrowedShaderReads()
            => current == null ? new DxbcParsingScope(borrowedShadersOnly: true) : null;
        internal Facts Find(ByteKey key) => entries.TryGetValue(key, out var value) ? value : null;

        // Conservative managed-storage estimate: 64 bytes per object/array plus payload,
        // with 256 bytes per dictionary record. The cap affects reuse only, never input support.
        internal Facts Admit(ByteKey key, long payloadBytes, string operation)
        {
            bool exists = entries.TryGetValue(key, out var facts);
            long bytes = checked(payloadBytes + (exists ? 0 : 256L + ArrayBytes(key.Bytes.Length, 1)));
            if (bytes <= MaximumRetainedBytes && bytes > MaximumRetainedBytes - retainedBytes
                && (operation == "integer-address" || operation == "structural-validation" || operation == "original2021-preserve" || operation == "original2021-link-source"))
                ReleaseDecodedShaders(bytes);
            if (bytes > MaximumRetainedBytes - retainedBytes)
            {
                ConversionMeasurements.Add("dxbc.cache." + operation + ".budget-bypasses");
                return null;
            }
            if (!exists)
            {
                facts = new Facts { Order = entries.Count };
                entries.Add(key.Snapshot(), facts);
                ConversionMeasurements.Add("dxbc.cache.entries");
            }
            retainedBytes += bytes;
            ConversionMeasurements.Add("dxbc.cache.admitted-estimated-bytes", bytes);
            ConversionMeasurements.Add("dxbc.cache." + operation + ".admissions");
            return facts;
        }

        private void ReleaseDecodedShaders(long requiredBytes)
        {
            // Completed proofs are smaller and avoid repeating the expensive work.
            // Drop only the cache reference. Active readers keep their immutable view.
            var candidates = new List<Facts>();
            foreach (var facts in entries.Values) if (facts.Shader != null) candidates.Add(facts);
            candidates.Sort((a, b) => a.Order.CompareTo(b.Order));
            foreach (var facts in candidates)
            {
                long released = ShaderBytes(facts.Shader);
                facts.Shader = null;
                retainedBytes -= released;
                ConversionMeasurements.Add("dxbc.cache.shader.evictions");
                ConversionMeasurements.Add("dxbc.cache.shader.evicted-estimated-bytes", released);
                ConversionMeasurements.Add("dxbc.cache.released-estimated-bytes", released);
                if (requiredBytes <= MaximumRetainedBytes - retainedBytes) return;
            }
        }

        internal static long ArrayBytes(int length, int elementBytes) => checked(64L + (long)length * elementBytes);
        internal static long SectionBytes(DxbcFormat.Section[] sections)
        {
            long size = ArrayBytes(sections.Length, 8);
            foreach (var section in sections)
                size = checked(size + 64 + ArrayBytes(section.Tag.Length, 2) + ArrayBytes(section.Data.Length, 1));
            return size;
        }
        internal static DxbcFormat.Section[] Copy(DxbcFormat.Section[] sections)
        {
            var result = new DxbcFormat.Section[sections.Length];
            for (var i = 0; i < result.Length; i++) result[i] = new DxbcFormat.Section(sections[i].Tag, (byte[])sections[i].Data.Clone());
            return result;
        }
        internal static long ShaderBytes(DxbcFormat.Shader shader)
        {
            // The ordinary decoder retains one stream, including its two header words.
            long size = 64 + ArrayBytes(shader.Instructions.Length, 8) + ArrayBytes(2, 4);
            foreach (var instruction in shader.Instructions)
            {
                size = checked(size + 80 + instruction.Words.Length * 4L
                    + (instruction.Operands.Length == 0 ? 0 : ArrayBytes(instruction.Operands.Length, 8)));
                foreach (var operand in instruction.Operands) size = checked(size + OperandBytes(operand));
            }
            return size;
        }
        private static long OperandBytes(DxbcFormat.Operand operand)
        {
            long size = 80 + (operand.Indices.Length == 0 ? 0 : ArrayBytes(operand.Indices.Length, 8));
            foreach (var index in operand.Indices) size = checked(size + 64 + (index.Relative == null ? 0 : OperandBytes(index.Relative)));
            return size;
        }
        internal static DxbcFormat.Shader Copy(DxbcFormat.Shader shader)
        {
            long start = ConversionMeasurements.IsEnabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            try { return CopyShaderSnapshot(shader); }
            finally
            {
                if (start != 0)
                {
                    ConversionMeasurements.Add("dxbc.shader.snapshot-copy.elapsed-ticks", System.Diagnostics.Stopwatch.GetTimestamp() - start);
                    ConversionMeasurements.Add("dxbc.shader.snapshot-copy.instructions", shader.Instructions.Length);
                    ConversionMeasurements.Add("dxbc.shader.snapshot-copy.operations");
                }
            }
        }
        private static DxbcFormat.Shader CopyShaderSnapshot(DxbcFormat.Shader shader)
        {
            var instructions = new DxbcFormat.Instruction[shader.Instructions.Length];
            for (var i = 0; i < instructions.Length; i++)
            {
                var source = shader.Instructions[i];
                var operands = source.Operands.Length == 0 ? Array.Empty<DxbcFormat.Operand>() : new DxbcFormat.Operand[source.Operands.Length];
                for (var j = 0; j < operands.Length; j++) operands[j] = Copy(source.Operands[j]);
                instructions[i] = new DxbcFormat.Instruction { Offset = source.Offset, Opcode = source.Opcode,
                    Words = source.Words, Suffix = source.Suffix, Operands = operands };
            }
            return new DxbcFormat.Shader { Version = shader.Version, Instructions = instructions };
        }
        private static DxbcFormat.Operand Copy(DxbcFormat.Operand source)
        {
            var indices = source.Indices.Length == 0 ? Array.Empty<DxbcFormat.OperandIndex>() : new DxbcFormat.OperandIndex[source.Indices.Length];
            for (var i = 0; i < indices.Length; i++)
            {
                var index = source.Indices[i];
                indices[i] = new DxbcFormat.OperandIndex { Immediate = index.Immediate, WordOffset = index.WordOffset,
                    Relative = index.Relative == null ? null : Copy(index.Relative) };
            }
            return new DxbcFormat.Operand { Words = source.Words, Start = source.Start, End = source.End,
                Kind = source.Kind, Selection = source.Selection, Components = source.Components, Modifier = source.Modifier,
                Literals = source.Literals, Indices = indices };
        }
        internal static long SignatureBytes(DxbcFormat.SignatureElement[] signature)
        {
            long size = ArrayBytes(signature.Length, 8);
            foreach (var element in signature) size = checked(size + 64 + ArrayBytes(element.Name.Length, 2));
            return size;
        }
        internal static DxbcFormat.SignatureElement[] Copy(DxbcFormat.SignatureElement[] signature)
        {
            var result = new DxbcFormat.SignatureElement[signature.Length];
            for (var i = 0; i < result.Length; i++)
            {
                var element = signature[i];
                result[i] = new DxbcFormat.SignatureElement { Name = element.Name, SemanticIndex = element.SemanticIndex,
                    SystemValue = element.SystemValue, ComponentType = element.ComponentType, Register = element.Register,
                    Mask = element.Mask, UsedMask = element.UsedMask };
            }
            return result;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            entries.Clear();
            ConversionMeasurements.Add("dxbc.cache.released-estimated-bytes", retainedBytes);
            retainedBytes = 0;
            current = previous;
        }
    }
}
