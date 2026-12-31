using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ShaderConversion.Core
{
    internal sealed class UnsupportedProgramException : Exception
    {
        internal ProgramRejectionKind Kind { get; }
        internal UnsupportedProgramException(string message, ProgramRejectionKind kind = ProgramRejectionKind.Unsupported) : base(message) { Kind = kind; }
    }

    // Bounded legacy DXBC format, not a general shader disassembler.
    internal static class DxbcFormat
    {
        // DXBC stores little-endian DWORDs; the fixed header precedes its section-offset table.
        private const int DwordSizeBytes = 4;
        private const int DwordAlignmentMask = 3;
        private const int ContainerMagic = 0x43425844; // ASCII "DXBC" in a little-endian DWORD.
        private const int ContainerHeaderSizeBytes = 32;
        private const int ContainerVersionOffsetBytes = 20;
        private const int ContainerSizeOffsetBytes = 24;
        private const int ContainerSectionCountOffsetBytes = 28;
        private const int SectionHeaderSizeBytes = 8;
        private const int ChecksumOffsetBytes = 4;
        private const int ChecksumDwordCount = 4;
        private const int SignatureHeaderSizeBytes = 8;
        private const int SignatureElementSizeBytes = 24;
        private const int SignatureRegisterCount = 32;
        // Bound parsing independently of register validation: 32 four-lane registers and two scalar sentinel families.
        private const int MaximumSignatureElementCount = 130;
        // D3D11.3 sections 7.3/22.3.36 count a complete temporary register for each indexable element.
        private const int MaximumTemporaryRegisters = 4096;
        private const int MaximumOperandNestingDepth = 8;
        private const int TextureResourceSlotCount = 128;
        private const int OpcodeMask = 0x7ff;
        private const int InstructionLengthShift = 24;
        private const int InstructionLengthMask = 0x7f;
        private const int InstructionControlsMask = 0x00fff800;

        internal const int Add = 0, And = 1, Break = 2, Continue = 7, Cut = 9, DerivRtx = 11, DerivRty = 12, DerivRtxCoarse = 122, DerivRtxFine = 123, DerivRtyCoarse = 124, DerivRtyFine = 125, Dp3 = 16, Ishl = 41, Mad = 50, Mov = 54, MovC = 55, Mul = 56, Ret = 62, RoundZ = 67, Rsq = 68, SampleD = 73, SampleB = 74;
        internal const int Ftoi = 27, Ieq = 32, Ilt = 34, Imad = 35, Imax = 36, Imin = 37, Imul = 38, Ine = 39, Ineg = 40, Ishr = 42, Not = 59, ResInfo = 61, Udiv = 78, Uge = 80, Umin = 84, Xor = 87;
        // D3D10_SB_OPCODE_TYPE, retained unchanged by the D3D11 token format.
        internal const int Case = 6, Default = 10, EndSwitch = 23, Switch = 76;
        internal const int DclCb = 89, DclInput = 95, DclInputSgv = 96, DclOutput = 101, DclOutputSiv = 103, DclTemps = 104, DclIndexableTemp = 105;
        internal const int CustomData = 53, Bfi = 140;
        internal const int Temp = 0, Input = 1, Output = 2, IndexableTemp = 3, Immediate32 = 4, Sampler = 6, Resource = 7, Cb = 8, ImmediateCb = 9, PrimitiveId = 11, OutputDepth = 12, Null = 13;
        internal const uint Position = 1, RenderTargetArrayIndex = 4, InstanceId = 8, IsFrontFace = 9;

        internal sealed class Section
        {
            internal string Tag;
            internal byte[] Data;
            internal Section(string tag, byte[] data) { Tag = tag; Data = data; }
        }

        internal sealed class OperandIndex
        {
            internal uint Immediate;
            internal int WordOffset;
            internal Operand Relative;
        }

        // The decoder owns the backing array. Subranges and cached snapshots may
        // share it, including after eviction. Rewriters must edit a separate copy.
        internal readonly struct WordView : IReadOnlyList<uint>
        {
            private readonly uint[] words;
            private readonly int start;
            internal int Length { get; }

            internal WordView(uint[] ownedWords) : this(ownedWords, 0, ownedWords.Length) { }

            // Used to pass generated operand words into a writer, which copies
            // them into its own instruction. A retained view needs owned words.
            public static implicit operator WordView(uint[] words) => words == null ? default : new WordView(words);

            private WordView(uint[] words, int start, int length)
            {
                this.words = words;
                this.start = start;
                Length = length;
            }

            public int Count => Length;
            public uint this[int index] => (uint)index < (uint)Length
                ? words[start + index] : throw new IndexOutOfRangeException();

            internal WordView Slice(int offset, int length)
            {
                if ((uint)offset > (uint)Length || (uint)length > (uint)(Length - offset))
                    throw new ArgumentOutOfRangeException();
                return length == 0 ? default : new WordView(words, start + offset, length);
            }

            internal uint[] ToArray() => Length == 0 ? Array.Empty<uint>() : DxbcFormat.Slice(words, start, Length);

            internal void CopyTo(uint[] destination, int offset)
            {
                if (Length != 0) Array.Copy(words, start, destination, offset, Length);
            }

            internal bool SequenceEqual(WordView other)
            {
                if (Length != other.Length) return false;
                for (int i = 0; i < Length; i++)
                    if (words[start + i] != other.words[other.start + i]) return false;
                return true;
            }

            internal bool SequenceEqual(uint[] other)
            {
                if (Length != other.Length) return false;
                for (int i = 0; i < Length; i++)
                    if (words[start + i] != other[i]) return false;
                return true;
            }

            internal bool All(Func<uint, bool> predicate)
            {
                foreach (var value in this) if (!predicate(value)) return false;
                return true;
            }

            internal void AppendTo(List<uint> destination)
            {
                foreach (var value in this) destination.Add(value);
            }

            public Enumerator GetEnumerator() => new Enumerator(this);
            IEnumerator<uint> IEnumerable<uint>.GetEnumerator() => GetEnumerator();
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

            public struct Enumerator : IEnumerator<uint>
            {
                private readonly WordView view;
                private int index;

                internal Enumerator(WordView view) { this.view = view; index = -1; }
                public uint Current => view[index];
                object IEnumerator.Current => Current;
                public bool MoveNext() => ++index < view.Length;
                public void Reset() => index = -1;
                public void Dispose() { }
            }
        }

        internal sealed class Operand
        {
            internal WordView Words;
            internal int Start, End, Kind, Selection, Components, Modifier;
            internal OperandIndex[] Indices;
            internal WordView Literals;

            internal bool HasRelativeIndex
            {
                get
                {
                    foreach (var index in Indices)
                        if (index.Relative != null) return true;
                    return false;
                }
            }

            internal IEnumerable<Operand> Walk()
            {
                yield return this;
                foreach (var index in Indices)
                    if (index.Relative != null)
                        foreach (var nested in index.Relative.Walk()) yield return nested;
            }

            internal OperandTraversal Traverse() => new OperandTraversal(this);

            internal struct OperandTraversal : IDisposable
            {
                private readonly Operand root;
                private bool returnedRoot;
                private IEnumerator<Operand> relativeWalk;

                internal OperandTraversal(Operand root)
                {
                    this.root = root;
                    returnedRoot = false;
                    relativeWalk = null;
                }

                public OperandTraversal GetEnumerator() => this;
                public Operand Current => relativeWalk == null ? root : relativeWalk.Current;

                public bool MoveNext()
                {
                    if (!returnedRoot)
                    {
                        returnedRoot = true;
                        return true;
                    }
                    if (relativeWalk == null)
                    {
                        if (!root.HasRelativeIndex) return false;
                        relativeWalk = root.Walk().GetEnumerator();
                        relativeWalk.MoveNext(); // Skip the root already returned above.
                    }
                    return relativeWalk.MoveNext();
                }

                public void Dispose() => relativeWalk?.Dispose();
            }
        }

        internal sealed class Instruction
        {
            internal WordView Words;
            internal int Offset, Opcode;
            internal Operand[] Operands;
            internal WordView Suffix;
        }

        // Callers prove the correspondence and compare or qualify the result.
        // Keep declaration flags, operand selections, modifiers and non-input words unchanged.
        internal static Instruction RemapInputRegisters(Instruction instruction, IReadOnlyDictionary<uint, uint> mapping)
        {
            uint[] words = null;
            foreach (var operand in instruction.Operands.SelectMany(value => value.Walk()).Where(value => value.Kind == Input))
            {
                uint register = 0;
                Require(operand.Indices.Length == 1 && operand.Indices[0].Relative == null
                    && mapping.TryGetValue(operand.Indices[0].Immediate, out register),
                    "Input operand lacks an exact direct register correspondence");
                var index = operand.Indices[0];
                if (index.Immediate == register) continue;
                if (words == null) words = instruction.Words.ToArray();
                words[index.WordOffset] = register;
            }
            return words == null ? instruction : DecodeOwnedInstruction(words);
        }

        internal sealed class Shader
        {
            internal uint Version;
            internal Instruction[] Instructions;
        }

        internal sealed class IndexableTemporaryLayout
        {
            internal readonly Dictionary<uint, Tuple<uint, int>> Banks = new Dictionary<uint, Tuple<uint, int>>();
            internal uint RegisterCount;

            internal void Declare(uint register, uint count, uint components)
            {
                RequireValid(components >= 1 && components <= 4, "Invalid indexable temporary component count");
                RequireValid(!Banks.ContainsKey(register), "Duplicate indexable temporary bank");
                Require(count > 0, "Empty indexable temporary banks are unsupported");
                // D3D11.3 sections 7.3/22.3.36 charge a full register per element,
                // even for .x banks. Bank labels are not allocation sizes.
                RequireLimit(count <= MaximumTemporaryRegisters - RegisterCount, "Indexable temporaries exceed the 4096-register budget");
                Banks.Add(register, Tuple.Create(count, (1 << (int)components) - 1));
                RegisterCount += count;
            }

            internal void RequireBudget(uint directRegisters)
                => RequireLimit((ulong)RegisterCount + directRegisters <= MaximumTemporaryRegisters, "Combined temporaries exceed the 4096-register budget");
        }

        internal sealed class SignatureElement
        {
            internal string Name;
            internal uint SemanticIndex, SystemValue, ComponentType, Register;
            internal int Mask, UsedMask;
        }

        internal static void Require(bool condition, string message)
        {
            if (!condition) throw new UnsupportedProgramException(message);
        }

        internal static void RequireValid(bool condition, string message)
        {
            if (!condition) throw new UnsupportedProgramException(message, ProgramRejectionKind.InvalidData);
        }

        internal static void RequireLimit(bool condition, string message)
        {
            if (!condition) throw new UnsupportedProgramException(message, ProgramRejectionKind.ResourceLimit);
        }

        internal static uint ReadUInt32(byte[] data, int offset)
        {
            return (uint)(data[offset] | data[offset + 1] << 8 | data[offset + 2] << 16 | data[offset + 3] << 24);
        }

        internal static void WriteUInt32(byte[] data, int offset, uint value)
        {
            data[offset] = (byte)value;
            data[offset + 1] = (byte)(value >> 8);
            data[offset + 2] = (byte)(value >> 16);
            data[offset + 3] = (byte)(value >> 24);
        }

        internal static T[] Slice<T>(T[] source, int offset, int count)
        {
            var result = new T[count];
            Array.Copy(source, offset, result, 0, count);
            return result;
        }

        internal static Section[] ParseContainer(byte[] data)
        {
            var scope = DxbcParsingScope.Current;
            if (scope == null || data == null) return ParseContainerUncached(data);
            ConversionMeasurements.Add("dxbc.cache.container.requests");
            var key = new DxbcParsingScope.ByteKey(data);
            var facts = scope.Find(key);
            if (facts?.Sections != null)
            {
                ConversionMeasurements.Add("dxbc.cache.container.hits");
                return DxbcParsingScope.Copy(facts.Sections);
            }
            var result = ParseContainerUncached(data);
            facts = scope.Admit(key, DxbcParsingScope.SectionBytes(result), "container");
            if (facts != null) facts.Sections = DxbcParsingScope.Copy(result);
            return result;
        }

        private static Section[] ParseContainerUncached(byte[] data)
        {
            ConversionMeasurements.Add("dxbc.container.parse.attempts");
            ConversionMeasurements.Add("dxbc.container.parse.input-bytes", data?.LongLength ?? 0);

            RequireValid(data.Length >= ContainerHeaderSizeBytes && ReadUInt32(data, 0) == ContainerMagic, "Not a DXBC container");
            Require(ReadUInt32(data, ContainerVersionOffsetBytes) == 1, "Invalid DXBC version/size");
            RequireValid(ReadUInt32(data, ContainerSizeOffsetBytes) == data.Length, "Invalid DXBC version/size");
            var count = ReadUInt32(data, ContainerSectionCountOffsetBytes);
            RequireValid(count > 0 && count <= (data.Length - ContainerHeaderSizeBytes) / DwordSizeBytes, "Invalid DXBC section count");
            var tableEnd = ContainerHeaderSizeBytes + (int)count * DwordSizeBytes;
            var sections = new List<Section>();
            var intervals = new List<Tuple<int, int>>();
            var tags = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < count; i++)
            {
                var offset = ReadUInt32(data, ContainerHeaderSizeBytes + i * DwordSizeBytes);
                RequireValid(offset % DwordSizeBytes == 0 && offset >= tableEnd && offset <= data.Length - SectionHeaderSizeBytes, "Invalid DXBC section offset");
                var size = ReadUInt32(data, (int)offset + DwordSizeBytes);
                RequireValid(size <= data.Length - (int)offset - SectionHeaderSizeBytes, "Truncated DXBC section");
                var end = (int)offset + SectionHeaderSizeBytes + (int)size;
                intervals.Add(Tuple.Create((int)offset, end));
                // Latin-1 preserves arbitrary four-byte tags so unknown chunks cannot alias a supported tag.
                var tag = new string(Enumerable.Range(0, 4).Select(j => (char)data[(int)offset + j]).ToArray());
                RequireValid(tags.Add(tag), "Duplicate DXBC section tags");
                sections.Add(new Section(tag, Slice(data, (int)offset + SectionHeaderSizeBytes, (int)size)));
            }
            var ordered = intervals.OrderBy(i => i.Item1).ToArray();
            for (var i = 1; i < ordered.Length; i++)
                RequireValid(ordered[i - 1].Item2 <= ordered[i].Item1, "Overlapping DXBC sections");
            return sections.ToArray();
        }

        internal static void ValidateChecksum(byte[] data)
        {
            var scope = DxbcParsingScope.Current;
            if (scope == null || data == null) { ValidateChecksumUncached(data); return; }
            ConversionMeasurements.Add("dxbc.cache.checksum.requests");
            var key = new DxbcParsingScope.ByteKey(data);
            var facts = scope.Find(key);
            if (facts != null && facts.Checksum)
            {
                ConversionMeasurements.Add("dxbc.cache.checksum.hits");
                return;
            }
            ValidateChecksumUncached(data);
            facts = scope.Admit(key, 0, "checksum");
            if (facts != null) facts.Checksum = true;
        }

        private static void ValidateChecksumUncached(byte[] data)
        {
            ConversionMeasurements.Add("dxbc.checksum.verify.attempts");
            ConversionMeasurements.Add("dxbc.checksum.verify.input-bytes", data?.LongLength ?? 0);

            var checksum = DxbcChecksum.Compute(data);
            for (var i = 0; i < ChecksumDwordCount; i++)
                RequireValid(ReadUInt32(data, ChecksumOffsetBytes + i * DwordSizeBytes) == checksum[i], "Invalid DXBC checksum");
        }

        internal static byte[] SerializeContainer(Section[] sections)
        {
            var size = (long)ContainerHeaderSizeBytes + sections.Length * (long)DwordSizeBytes;
            foreach (var section in sections)
                size = ((size + DwordAlignmentMask) & ~(long)DwordAlignmentMask) + SectionHeaderSizeBytes + section.Data.Length;
            if (size > int.MaxValue) throw new OverflowException("The converted DXBC container exceeds the managed array size limit.");
            var data = new byte[(int)size];
            WriteUInt32(data, 0, ContainerMagic);
            WriteUInt32(data, ContainerVersionOffsetBytes, 1);
            WriteUInt32(data, ContainerSizeOffsetBytes, (uint)data.Length);
            WriteUInt32(data, ContainerSectionCountOffsetBytes, (uint)sections.Length);
            var cursor = ContainerHeaderSizeBytes + sections.Length * DwordSizeBytes;
            for (var i = 0; i < sections.Length; i++)
            {
                cursor = checked((cursor + DwordAlignmentMask) & ~DwordAlignmentMask);
                WriteUInt32(data, ContainerHeaderSizeBytes + i * DwordSizeBytes, (uint)cursor);
                var section = sections[i];
                for (var j = 0; j < 4; j++) data[cursor + j] = (byte)section.Tag[j];
                WriteUInt32(data, cursor + DwordSizeBytes, (uint)section.Data.Length);
                Buffer.BlockCopy(section.Data, 0, data, cursor + SectionHeaderSizeBytes, section.Data.Length);
                cursor += SectionHeaderSizeBytes + section.Data.Length;
            }
            var checksum = DxbcChecksum.Compute(data);
            for (var i = 0; i < ChecksumDwordCount; i++) WriteUInt32(data, ChecksumOffsetBytes + i * DwordSizeBytes, checksum[i]);
            return data;
        }

        internal static bool IsRegister(Operand operand, int kind, uint? register = null)
        {
            return operand.Kind == kind && operand.Indices.Length == 1 && operand.Indices[0].Relative == null
                && (!register.HasValue || operand.Indices[0].Immediate == register.Value);
        }

        internal static bool ScalarX(Operand operand) => operand.Selection == 2 && operand.Components == 0;

        private static Operand DecodeOperand(WordView words, int start, int depth = 0)
        {
            RequireLimit(depth < MaximumOperandNestingDepth, "Truncated/deeply nested operand");
            RequireValid(start < words.Length, "Truncated/deeply nested operand");
            var token = words[start];
            var components = (int)(token & 3);
            var selection = (int)((token >> 2) & 3);
            var kind = (int)((token >> 12) & 0xff);
            var dimensions = (int)((token >> 20) & 3);
            if (!(kind == Temp || kind == Input || kind == Output || kind == IndexableTemp || kind == Immediate32 || kind == Cb || kind == ImmediateCb
                || kind == Sampler || kind == Resource || kind == PrimitiveId || kind == OutputDepth || kind == Null))
                throw new UnsupportedProgramException("Unsupported operand type " + kind);
            // oDepth is a scalar, unindexed special output, never a numbered o# register.
            if (kind == OutputDepth) RequireValid(token == 0xc001u, "Invalid scalar depth-output operand encoding");
            Require(components <= 2 && (components != 0 || kind == Sampler || kind == Resource || kind == PrimitiveId || kind == Null), "Unsupported operand component count");
            Require(kind != Temp && kind != Input && kind != Output && kind != IndexableTemp && kind != Cb && kind != ImmediateCb || components == 2, "Register operands must use four-component encoding");
            if (kind == Immediate32) Require((token & 0xffc) == 0, "Reserved immediate-literal selection bits are set");
            else if (components <= 1) Require((token & 0xffc) == 0, "Reserved scalar operand bits are set");
            else
            {
                RequireValid(selection == 0 || selection == 1 || selection == 2, "Invalid operand component selection");
                if (selection == 0) RequireValid((token & 0xf00) == 0 && (token & 0xf0) != 0, "Invalid operand component mask");
                if (selection == 2) Require((token & 0xfc0) == 0, "Reserved select-one bits are set");
            }
            var expectedDimensions = kind == Immediate32 || kind == PrimitiveId || kind == OutputDepth || kind == Null ? 0 : kind == Cb || kind == IndexableTemp ? 2 : 1;
            if (kind == IndexableTemp) RequireValid(dimensions == 2, "Indexable temporary operands require bank and element indices");
            Require(dimensions == expectedDimensions || kind == Input && dimensions == 2, "Unsupported operand dimensions");
            Require(((token & 0x7fffffff) >> (22 + dimensions * 3)) == 0, "Reserved operand indexing bits are set");
            var cursor = start + 1;
            var modifier = 0;
            if ((token & 0x80000000) != 0)
            {
                RequireValid(cursor < words.Length, "Truncated extended operand");
                Require((kind == Temp || kind == Input || kind == Output || kind == Cb || kind == ImmediateCb)
                    && (words[cursor] == 0x1 || words[cursor] == 0x41 || words[cursor] == 0x81 || words[cursor] == 0xc1), "Unsupported operand extension");
                modifier = (int)(words[cursor] >> 6) & 3;
                cursor++;
            }
            var indices = dimensions == 0 ? Array.Empty<OperandIndex>() : new OperandIndex[dimensions];
            for (var dimension = 0; dimension < dimensions; dimension++)
            {
                var representation = (token >> (22 + dimension * 3)) & 7;
                Require(representation == 0 || representation == 2 || representation == 3, "Unsupported operand index representation");
                RequireValid(cursor < words.Length, "Truncated operand index");
                var index = new OperandIndex { WordOffset = cursor, Immediate = representation == 2 ? 0 : words[cursor++] };
                if (representation == 2 || representation == 3)
                {
                    Require((kind == Cb || kind == IndexableTemp) && dimension == 1 || kind == ImmediateCb && dimension == 0
                        || kind == Input && dimensions == 2 && dimension == 0, "Unsupported relative index dimension");
                    index.Relative = DecodeOperand(words, cursor, depth + 1);
                    Require(IsRegister(index.Relative, Temp) && index.Relative.Selection == 2 && index.Relative.Modifier == 0,
                        "Relative index must be a scalar temporary");
                    cursor = index.Relative.End;
                }
                indices[dimension] = index;
            }
            var literalCount = kind == Immediate32 ? components == 1 ? 1 : 4 : 0;
            RequireValid(literalCount <= words.Length - cursor, "Truncated immediate operand");
            var literals = words.Slice(cursor, literalCount);
            cursor += literalCount;
            return new Operand
            {
                Words = words.Slice(start, cursor - start), Start = start, End = cursor, Kind = kind,
                Selection = selection, Components = (int)((token >> 4) & 0xff), Indices = indices,
                Literals = literals, Modifier = modifier
            };
        }

        internal static bool IsDeclaration(int opcode)
        {
            return opcode == CustomData || opcode == 88 || opcode == DclCb || opcode == 90 || opcode >= 92 && opcode <= 106 || opcode == DxbcStructuredParticleFormat.DclStructured;
        }

        internal static Instruction DecodeInstruction(uint[] words, int offset = 0)
            => DecodeOwnedInstruction((uint[])words.Clone(), offset);

        internal static Instruction DecodeOwnedInstruction(uint[] words, int offset = 0)
            => DecodeInstruction(new WordView(words), offset);

        internal static Instruction DecodeInstruction(WordView words, int offset = 0)
            => DecodeInstructionCore(words, offset, conditionalReturn: false);

        internal static Instruction DecodeGeometryConditionalReturn(WordView words, int offset)
            => DecodeInstructionCore(words, offset, conditionalReturn: true);

        private static Instruction DecodeInstructionCore(WordView words, int offset, bool conditionalReturn)
        {
            RequireValid(words.Length > 0, "Empty instruction");
            var token = words[0];
            // Original geometry RETC uses the same control and operand form as IF.
            var opcode = conditionalReturn ? 31 : (int)(token & OpcodeMask);
            if (opcode == CustomData) return DxbcImmediateConstantBuffer.Decode(words, offset);
            int arity;
            switch (opcode)
            {
                case Add: case And: case 14: case 15: case Dp3: case 17: case 24: case 29: case 30: case 33:
                case Ieq: case Ilt: case Imax: case Imin: case Ine: case Xor: case Ishl: case Ishr: case 45: case 49: case 51: case 52: case Mul: case 57: case 60: case ResInfo: case 77: case 79: case Uge: case Umin: case 85: arity = 3; break;
                case Imad: case Imul: case Mad: case 55: case 69: case Udiv: case DxbcStructuredParticleFormat.Ubfe: case DxbcStructuredParticleFormat.LoadStructured: arity = 4; break;
                case 71: case 72: case SampleB: case Bfi: arity = 5; break;
                case SampleD: arity = 6; break;
                case DerivRtx: case DerivRty: case DerivRtxCoarse: case DerivRtyCoarse: case DerivRtxFine: case DerivRtyFine: case Ftoi: case Ineg: case Not: case 25: case 26: case 28: case 43: case 47: case Mov: case 64: case 65: case 66: case RoundZ: case Rsq: case 75: case 86: case DxbcStructuredParticleFormat.Rcp: arity = 2; break;
                case Case: case Switch: case 3: case 13: case 31: case 88: case DclCb: case 90: case DclInput: case DclInputSgv: case 97:
                case 98: case 99: case 100: case DclOutput: case 102: case DclOutputSiv: case DxbcStructuredParticleFormat.DclStructured: arity = 1; break;
                case Default: case EndSwitch: case Break: case Continue: case Cut: case 18: case 19: case 21: case 22: case 48: case Ret: case 92: case 93: case 94: case DclTemps: case DclIndexableTemp: case 106: arity = 0; break;
                default: throw new UnsupportedProgramException("Unsupported opcode " + opcode + " at token " + offset);
            }
            RequireValid(((token >> InstructionLengthShift) & InstructionLengthMask) == words.Length, "Invalid instruction length");
            if (DxbcStructuredControlFlow.IsSwitchToken(opcode))
                RequireValid((token & InstructionControlsMask) == 0, "Reserved SWITCH instruction controls are set");
            var allowedControls = opcode == DclCb || opcode == 90 || opcode == 106 ? 0x800u
                : opcode == 88 || opcode == 92 || opcode == 93 ? 0xf800u
                : opcode == 98 || opcode == 99 || opcode == 100 ? 0x7800u
                : opcode == 3 || opcode == 13 || opcode == 31 ? 0x40000u
                : opcode == ResInfo ? 0x1800u
                : opcode == Add || opcode == DerivRtx || opcode == DerivRty || opcode == DerivRtxCoarse || opcode == DerivRtyCoarse || opcode == DerivRtxFine || opcode == DerivRtyFine || opcode == 14 || opcode == 15 || opcode == Dp3 || opcode == 17 || opcode == 25 || opcode == 26
                    || opcode == 43 || opcode == 47 || opcode == Mad || opcode == 51 || opcode == 52 || opcode == Mov || opcode == 55
                    || opcode == Mul || opcode == 64 || opcode == 65 || opcode == 66 || opcode == RoundZ || opcode == Rsq || opcode == 75 || opcode == 86 ? 0x2000u : 0;
            Require((token & InstructionControlsMask & ~allowedControls) == 0, "Unsupported instruction controls");
            var cursor = opcode == DxbcStructuredParticleFormat.LoadStructured ? DxbcStructuredParticleFormat.OriginalSourceOperandStart(words) : DxbcSampleExtensions.OperandStart(words, opcode);
            var operands = arity == 0 ? Array.Empty<Operand>() : new Operand[arity];
            for (var i = 0; i < arity; i++)
            {
                operands[i] = DecodeOperand(words, cursor);
                cursor = operands[i].End;
            }
            var suffixCount = opcode == 88 || opcode == DclInputSgv || opcode == 97 || opcode == 99 || opcode == 100
                || opcode == 102 || opcode == DclOutputSiv || opcode == 94 || opcode == DclTemps || opcode == DxbcStructuredParticleFormat.DclStructured ? 1 : opcode == DclIndexableTemp ? 3 : 0;
            RequireValid(words.Length - cursor == suffixCount, "Instruction operand/suffix mismatch");
            if (opcode == ResInfo)
            {
                // Result representation is independent of the bound texture's texel type.
                // Keep the original FLOAT, RCPFLOAT or UINT query and infer no extent from it.
                Require((token & 0x1800u) != 0x1800u, "Unsupported RESINFO return representation");
                var destination = operands[0]; var mip = operands[1]; var resource = operands[2];
                Require((IsRegister(destination, Temp) || IsRegister(destination, Output))
                    && destination.Selection == 0 && destination.Modifier == 0, "RESINFO requires a direct masked destination");
                Require(mip.Modifier == 0 && (mip.Kind == Immediate32 ? mip.Literals.Length == 1
                    : (mip.Kind == Temp || mip.Kind == Input || mip.Kind == Cb) && mip.Selection == 2),
                    "RESINFO requires an unmodified scalar mip source");
                Require(IsRegister(resource, Resource) && resource.Modifier == 0 && resource.Selection == 1,
                    "RESINFO requires a direct texture resource and result swizzle");
            }
            if (opcode == Bfi)
            {
                // SM5 BFI reads four raw integer sources. It has no source modifiers or saturation controls.
                var destination = operands[0];
                Require((destination.Kind == Temp || destination.Kind == Output || destination.Kind == IndexableTemp)
                    && destination.Selection == 0 && destination.Modifier == 0, "Unsupported BFI destination");
                foreach (var source in operands.Skip(1))
                    Require(source.Modifier == 0 && (source.Kind == Immediate32
                        || (source.Kind == Temp || source.Kind == Input || source.Kind == IndexableTemp
                            || source.Kind == Cb || source.Kind == ImmediateCb) && (source.Selection == 1 || source.Selection == 2)),
                        "Unsupported BFI source operand");
            }
            DxbcDepthOutput.ValidateOperands(opcode, operands);
            return new Instruction { Words = words, Offset = offset, Opcode = conditionalReturn ? 63 : opcode,
                Operands = operands, Suffix = words.Slice(cursor, suffixCount) };
        }

        internal static Shader DecodeShader(byte[] data)
            => DecodeShaderCore(data, DxbcParsingScope.Current, borrow: false);

        internal static Instruction ReplaceOperands(Instruction source, uint[][] operands)
            => ReplaceOperands(source, Array.ConvertAll(operands, operand => (WordView)operand));

        internal static Instruction ReplaceOperands(Instruction source, WordView[] operands)
        {
            int head = source.Operands.Length == 0 ? source.Words.Length : source.Operands[0].Start;
            long length = head + (long)source.Suffix.Length;
            foreach (var operand in operands) length += operand.Length;
            RequireLimit(length <= InstructionLengthMask, "Rewritten instruction exceeds its token-length field");
            var words = new uint[(int)length];
            source.Words.Slice(0, head).CopyTo(words, 0);
            int cursor = head;
            foreach (var operand in operands)
            {
                operand.CopyTo(words, cursor);
                cursor += operand.Length;
            }
            source.Suffix.CopyTo(words, cursor);
            words[0] = words[0] & 0x80ffffffu | (uint)words.Length << InstructionLengthShift;
            return DecodeOwnedInstruction(words, source.Offset);
        }

        // For synchronous read-only analysis. Do not mutate the graph or let it
        // escape the caller. All ordinary decoders continue to get owned copies.
        internal static Shader BorrowDecodedShader(byte[] data)
            => DecodeShaderCore(data, DxbcParsingScope.CurrentForShaderBorrow, borrow: true);

        private static Shader DecodeShaderCore(byte[] data, DxbcParsingScope scope, bool borrow)
        {
            if (scope == null || data == null) return DecodeShaderUncached(data);
            ConversionMeasurements.Add("dxbc.cache.shader.requests");
            var key = new DxbcParsingScope.ByteKey(data);
            var facts = scope.Find(key);
            if (facts?.Shader != null)
            {
                ConversionMeasurements.Add("dxbc.cache.shader.hits");
                if (borrow)
                {
                    ConversionMeasurements.Add("dxbc.cache.shader.borrowed-hits");
                    return facts.Shader;
                }
                return DxbcParsingScope.Copy(facts.Shader);
            }
            var result = DecodeShaderUncached(data);
            facts = scope.Admit(key, DxbcParsingScope.ShaderBytes(result), "shader");
            if (facts != null) facts.Shader = borrow ? result : DxbcParsingScope.Copy(result);
            return result;
        }

        private static Shader DecodeShaderUncached(byte[] data)
        {
            long start = ConversionMeasurements.IsEnabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            try { return DecodeShaderUncachedCore(data); }
            finally { if (start != 0) ConversionMeasurements.Add("dxbc.shader.decode.elapsed-ticks", System.Diagnostics.Stopwatch.GetTimestamp() - start); }
        }
        private static Shader DecodeShaderUncachedCore(byte[] data)
        {
            ConversionMeasurements.Add("dxbc.shader.decode.attempts");
            ConversionMeasurements.Add("dxbc.shader.decode.input-bytes", data?.LongLength ?? 0);

            RequireValid(data.Length % DwordSizeBytes == 0, "Token data is not DWORD-aligned");
            var words = new uint[data.Length / DwordSizeBytes];
            for (var i = 0; i < words.Length; i++) words[i] = ReadUInt32(data, i * DwordSizeBytes);
            RequireValid(words.Length >= 2 && words[1] == words.Length, "Invalid shader token count");
            DxbcProgramModel.RequireSupported(words[0]);
            var stream = new WordView(words);
            var instructions = new List<Instruction>();
            for (var cursor = 2; cursor < words.Length;)
            {
                int length = InstructionLength(words[cursor], words.Length - cursor > 1 ? words[cursor + 1] : 0, words.Length - cursor);
                var instruction = DecodeInstruction(stream.Slice(cursor, length), cursor);
                ValidateInstructionModel(words[0], instruction);
                instructions.Add(instruction);
                cursor += length;
            }
            ValidateResourceInfo(instructions);
            DxbcImmediateConstantBuffer.Validate(instructions);
            return new Shader { Version = words[0], Instructions = instructions.ToArray() };
        }

        internal static void ValidateInstructionModel(uint version, Instruction instruction)
        {
            int opcode = instruction.Opcode;
            Require(opcode != DerivRtx && opcode != DerivRty || version >> 16 == 0,
                "Derivatives require a pixel shader");
            Require(opcode != DerivRtxCoarse && opcode != DerivRtyCoarse && opcode != DerivRtxFine && opcode != DerivRtyFine || version == 0x50u,
                "Explicit derivatives require an SM5.0 pixel shader");
            Require(opcode != Bfi || (version & 0xffffu) == 0x50u, "BFI requires SM5.0");
            DxbcSampleExtensions.RequireModel(version, instruction);
            DxbcStructuredParticleFormat.RequireModel(version, instruction);
        }

        internal static int InstructionLength(uint token, uint customLength, int remaining)
        {
            // CUSTOMDATA DWORD 1 includes both descriptor/length words. Its opcode
            // descriptor has no normal seven-bit instruction-length field.
            uint length = (token & OpcodeMask) == CustomData ? customLength : token >> InstructionLengthShift & InstructionLengthMask;
            RequireValid(length >= ((token & OpcodeMask) == CustomData ? 2u : 1u) && length <= remaining,
                "Truncated instruction");
            return (int)length;
        }

        internal static void ValidateResourceInfo(IEnumerable<Instruction> instructions)
        {
            DxbcSampleExtensions.ValidateResources(instructions);
            foreach (var instruction in instructions.Where(i => i.Opcode == ResInfo))
            {
                var slot = instruction.Operands[2].Indices[0].Immediate;
                var declarations = instructions.Where(i => i.Opcode == 88 && IsRegister(i.Operands[0], Resource, slot)).ToArray();
                RequireValid(slot < TextureResourceSlotCount && declarations.Length == 1, "RESINFO requires one declared texture view");
                // All results come from the original bound view, including its
                // mip count and out-of-range behavior. No host extent is inferred.
                var declaration = declarations[0];
                int dimension = (int)(declaration.Words[0] >> 11 & 31);
                bool extended = (instruction.Words[0] & 0x80000000u) != 0;
                if (extended)
                {
                    DxbcSampleExtensions.ValidateResource(instruction, dimension);
                    Require(declaration.Suffix[0] == 0x5555, "RESINFO extension/resource return type mismatch");
                }
                Require(dimension == 3 || dimension == 6 || dimension == 8,
                    "RESINFO supports unchanged Texture2D, TextureCube or Texture2DArray views only");
            }
        }

        internal static byte[] EncodeShader(uint version, List<Instruction> instructions)
        {
            var words = new List<uint> { version, 0 };
            foreach (var instruction in instructions)
            {
                DecodeInstruction(instruction.Words);
                instruction.Words.AppendTo(words);
            }
            words[1] = (uint)words.Count;
            var data = new byte[checked(words.Count * DwordSizeBytes)];
            for (var i = 0; i < words.Count; i++) WriteUInt32(data, i * DwordSizeBytes, words[i]);
            BorrowDecodedShader(data);
            return data;
        }

        // The retargeter decodes the source and decodes each changed or inserted instruction.
        // Validate the resulting model and cross-instruction rules before writing those words.
        internal static byte[] EncodeDecodedShader(uint version, List<Instruction> instructions)
        {
            DxbcProgramModel.RequireSupported(version);
            int wordCount = 2;
            foreach (var instruction in instructions)
            {
                ValidateInstructionModel(version, instruction);
                wordCount = checked(wordCount + instruction.Words.Length);
            }
            ValidateResourceInfo(instructions);
            DxbcImmediateConstantBuffer.Validate(instructions);

            var data = new byte[checked(wordCount * DwordSizeBytes)];
            WriteUInt32(data, 0, version);
            WriteUInt32(data, DwordSizeBytes, (uint)wordCount);
            int offset = 2 * DwordSizeBytes;
            foreach (var instruction in instructions)
            foreach (uint word in instruction.Words)
            {
                WriteUInt32(data, offset, word);
                offset += DwordSizeBytes;
            }
            return data;
        }

        internal static SignatureElement[] DecodeSignature(byte[] data)
        {
            var scope = DxbcParsingScope.Current;
            if (scope == null || data == null) return DecodeSignatureUncached(data);
            ConversionMeasurements.Add("dxbc.cache.signature.requests");
            var key = new DxbcParsingScope.ByteKey(data);
            var facts = scope.Find(key);
            if (facts?.Signature != null)
            {
                ConversionMeasurements.Add("dxbc.cache.signature.hits");
                return DxbcParsingScope.Copy(facts.Signature);
            }
            var result = DecodeSignatureUncached(data);
            facts = scope.Admit(key, DxbcParsingScope.SignatureBytes(result), "signature");
            if (facts != null) facts.Signature = DxbcParsingScope.Copy(result);
            return result;
        }

        private static SignatureElement[] DecodeSignatureUncached(byte[] data)
        {
            ConversionMeasurements.Add("dxbc.signature.decode.attempts");
            ConversionMeasurements.Add("dxbc.signature.decode.input-bytes", data?.LongLength ?? 0);

            RequireValid(data.Length >= SignatureHeaderSizeBytes, "Truncated legacy signature");
            var count = ReadUInt32(data, 0);
            Require(ReadUInt32(data, DwordSizeBytes) == SignatureHeaderSizeBytes, "Unsupported signature table");
            RequireLimit(count <= MaximumSignatureElementCount, "Unsupported signature table");
            RequireValid(SignatureHeaderSizeBytes + count * SignatureElementSizeBytes <= data.Length, "Unsupported signature table");
            var tableEnd = SignatureHeaderSizeBytes + (int)count * SignatureElementSizeBytes;
            var elements = new List<SignatureElement>();
            var keys = new HashSet<Tuple<string, uint>>();
            for (var i = 0; i < count; i++)
            {
                var cursor = SignatureHeaderSizeBytes + i * SignatureElementSizeBytes;
                var nameOffset = ReadUInt32(data, cursor);
                RequireValid(nameOffset >= tableEnd && nameOffset < data.Length, "Invalid semantic name offset");
                var end = Array.IndexOf(data, (byte)0, (int)nameOffset);
                RequireValid(end > nameOffset, "Missing/empty semantic name");
                for (var j = (int)nameOffset; j < end; j++)
                    Require(data[j] >= 32 && data[j] < 127, "Non-ASCII semantic name");
                var element = new SignatureElement
                {
                    Name = Encoding.ASCII.GetString(data, (int)nameOffset, end - (int)nameOffset),
                    SemanticIndex = ReadUInt32(data, cursor + 4), SystemValue = ReadUInt32(data, cursor + 8),
                    ComponentType = ReadUInt32(data, cursor + 12), Register = ReadUInt32(data, cursor + 16),
                    Mask = data[cursor + 20], UsedMask = data[cursor + 21]
                };
                Require((element.Register < SignatureRegisterCount || element.Register == uint.MaxValue && (element.SystemValue == 7
                    || element.SystemValue == 0 && element.Name.Equals("SV_Depth", StringComparison.OrdinalIgnoreCase))) && element.ComponentType >= 1 && element.ComponentType <= 3
                    && element.Mask > 0 && element.Mask <= 15 && element.UsedMask <= 15
                    && data[cursor + 22] == 0 && data[cursor + 23] == 0, "Unsupported signature element");
                RequireValid(keys.Add(Tuple.Create(element.Name.ToUpperInvariant(), element.SemanticIndex)), "Duplicate signature semantic");
                elements.Add(element);
            }
            return elements.ToArray();
        }

        // Write only to a private copy of a decoded ISGN table.
        internal static void SetInputMasks(byte[] data, int index, byte declared, byte used)
        {
            int cursor = checked(SignatureHeaderSizeBytes + index * SignatureElementSizeBytes);
            data[cursor + 20] = declared;
            data[cursor + 21] = used;
        }

        internal static byte[] AppendSignature(byte[] data, string name, uint system, int register, int usedMask)
        {
            var elements = DecodeSignature(data);
            var insertion = SignatureHeaderSizeBytes + elements.Length * SignatureElementSizeBytes;
            var nameBytes = Encoding.ASCII.GetBytes(name);
            var length = checked(data.Length + SignatureElementSizeBytes + nameBytes.Length + 1);
            var result = new byte[checked((length + DwordAlignmentMask) & ~DwordAlignmentMask)];
            Buffer.BlockCopy(data, 0, result, 0, insertion);
            Buffer.BlockCopy(data, insertion, result, insertion + SignatureElementSizeBytes, data.Length - insertion);
            WriteUInt32(result, 0, (uint)elements.Length + 1);
            for (var i = 0; i < elements.Length; i++)
                WriteUInt32(result, SignatureHeaderSizeBytes + i * SignatureElementSizeBytes, ReadUInt32(data, SignatureHeaderSizeBytes + i * SignatureElementSizeBytes) + SignatureElementSizeBytes);
            WriteUInt32(result, insertion, (uint)data.Length + SignatureElementSizeBytes);
            WriteUInt32(result, insertion + 8, system);
            WriteUInt32(result, insertion + 12, 1);
            WriteUInt32(result, insertion + 16, (uint)register);
            result[insertion + 20] = 1;
            result[insertion + 21] = (byte)usedMask;
            Buffer.BlockCopy(nameBytes, 0, result, data.Length + SignatureElementSizeBytes, nameBytes.Length);
            DecodeSignature(result);
            return result;
        }

        internal static uint[] Register(int kind, uint register, bool destination)
        {
            return new[] { 2u | (destination ? 0x10u : 0xau) | (uint)kind << 12 | 1u << 20, register };
        }

        internal static Instruction NewInstruction(int opcode, uint[][] operands, uint[] suffix = null)
        {
            var words = new List<uint> { (uint)opcode };
            foreach (var operand in operands) words.AddRange(operand);
            if (suffix != null) words.AddRange(suffix);
            words[0] |= (uint)words.Count << InstructionLengthShift;
            return DecodeOwnedInstruction(words.ToArray());
        }

        internal static Instruction NewInstruction(int opcode, WordView[] operands, WordView suffix = default)
        {
            var words = new List<uint> { (uint)opcode };
            foreach (var operand in operands) operand.AppendTo(words);
            suffix.AppendTo(words);
            words[0] |= (uint)words.Count << InstructionLengthShift;
            return DecodeOwnedInstruction(words.ToArray());
        }
    }
}
