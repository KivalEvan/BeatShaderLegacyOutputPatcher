using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using K4os.Compression.LZ4;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal sealed class UnsupportedShaderException : Exception
    {
        internal UnsupportedShaderException(string message)
            : this(message, System.Array.Empty<ShaderRuleAttempt>())
        {
        }

        internal UnsupportedShaderException(string message, IReadOnlyList<ShaderRuleAttempt> attempts)
            : this(message, null, attempts) { }

        internal UnsupportedShaderException(string message, Exception innerException, IReadOnlyList<ShaderRuleAttempt> attempts)
            : base(message, innerException) { RuleAttempts = attempts; }

        internal IReadOnlyList<ShaderRuleAttempt> RuleAttempts { get; }
    }

    internal sealed class UnityProgram
    {
        private const int HeaderLength = 24;
        private const int CodeHeaderLength = 6;
        private const int MaximumKeywordCount = 256;
        private const int DxDataHeaderV2ExtensionSizeBytes = 32;
        private const int DxbcContainerHeaderSizeBytes = 32;
        private const int DxbcContainerLengthOffsetBytes = 24;
        private const int DxbcSectionCountOffsetBytes = 28;
        private const int DxbcSectionHeaderSizeBytes = 8;
        private const int MinimumShaderModelSectionSizeBytes = 12;
        // Little-endian FourCC words for the two executable DXBC section forms.
        private const int ShdrSectionTag = 0x52444853; // SHDR
        private const int ShexSectionTag = 0x58454853; // SHEX
        private const int MaximumVertexChannelCount = 32;

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        internal readonly int Version;
        internal uint ProgramType;
        private readonly byte[] Header;
        private readonly byte[] CodeHeader;
        internal byte[] Dxbc;
        internal byte[] Bindings;
        internal string[] Keywords;
        internal readonly string[] LocalKeywords;

        private UnityProgram(
            int version,
            uint programType,
            byte[] header,
            byte[] codeHeader,
            byte[] dxbc,
            byte[] bindings,
            string[] keywords,
            string[] localKeywords)
        {
            Version = version;
            ProgramType = programType;
            Header = header;
            CodeHeader = codeHeader;
            Dxbc = dxbc;
            Bindings = bindings;
            Keywords = keywords;
            LocalKeywords = localKeywords;
        }

        // Recognized flat envelopes share the keyword/code-length prefix; only 201806140 adds local keys.
        // Foreign code and binding payloads stay opaque and are never parsed as DXBC.
        internal static Tuple<string[], string[]> ReadOpaqueKeywords(ReadOnlyMemory<byte> data)
        {
            RequireValid(data.Length >= HeaderLength + 4, "Truncated foreign shader envelope");
            uint version = ReadUInt32(data.Span, 0);
            Require(version == 201609010u || version == 201708220u || version == 201802150u || version == 201806140u,
                "Incompatible foreign shader envelope");
            int cursor = HeaderLength;
            var global = ReadKeywordArray(data, ref cursor);
            var local = version == 201806140u ? ReadKeywordArray(data, ref cursor) : new string[0];
            RequireValid(cursor <= data.Length - 4, "Missing shader code length");
            uint size = ReadUInt32(data.Span, cursor);
            RequireValid(size <= (uint)(data.Length - cursor - 4), "Truncated shader code");
            return Tuple.Create(global, local);
        }

        // Used after Core container validation. This reads only the declared model;
        // it neither decodes nor retargets an original, unselected stereo program.
        internal void RequireMetadataModel()
        {
            uint expected;
            switch (ProgramType)
            {
                case 15: expected = 0x10040; break;
                case 16: expected = 0x10050; break;
                case 17: expected = 0x40; break;
                case 18: expected = 0x50; break;
                case 19: expected = 0x20040; break;
                case 20: expected = 0x20050; break;
                case 21: expected = 0x30050; break;
                case 22: expected = 0x40050; break;
                default: return;
            }
            RequireValid(Dxbc.Length >= DxbcContainerHeaderSizeBytes, "Truncated DXBC model declaration");
            uint count = ReadUInt32(Dxbc, DxbcSectionCountOffsetBytes);
            RequireValid(count <= (Dxbc.Length - DxbcContainerHeaderSizeBytes) / 4, "Truncated DXBC section directory");
            for (int i = 0; i < count; i++)
            {
                uint offset = ReadUInt32(Dxbc, DxbcContainerHeaderSizeBytes + i * 4);
                RequireValid(offset <= Dxbc.Length - DxbcSectionHeaderSizeBytes, "Truncated DXBC section header");
                uint tag = ReadUInt32(Dxbc, (int)offset);
                if (tag != ShdrSectionTag && tag != ShexSectionTag) continue;
                RequireValid(offset <= Dxbc.Length - MinimumShaderModelSectionSizeBytes, "Truncated DXBC model section");
                RequireValid(ReadUInt32(Dxbc, (int)offset + DxbcSectionHeaderSizeBytes) == expected,
                    "GPU program metadata differs from the original DXBC shader model");
                return;
            }
            RequireValid(false, "Missing DXBC model section");
        }

        internal static UnityProgram Parse(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            return ParseView(data);
        }

        internal static UnityProgram ParseView(ReadOnlyMemory<byte> source)
        {
            var data = source.Span;
            RequireValid(data.Length >= 4, "Truncated shader subprogram");
            uint serializedVersion = ReadUInt32(data, 0);
            Require(
                serializedVersion == 201609010u || serializedVersion == 201708220u || serializedVersion == 201802150u || serializedVersion == 201806140u || serializedVersion == 202012090u,
                "Unsupported Unity subprogram serialization version");

            RequireValid(data.Length >= HeaderLength + 4, "Truncated shader subprogram");

            byte[] header = data.Slice(0, HeaderLength).ToArray();
            uint programType = ReadUInt32(data, 4);
            int cursor = HeaderLength;
            string[] keywords = ReadKeywordArray(source, ref cursor);
            // The 201802150 envelope retains one keyword array despite using
            // the newer texture-binding packing. Local keywords arrive later.
            string[] localKeywords = serializedVersion == 201806140u
                ? ReadKeywordArray(source, ref cursor)
                : System.Array.Empty<string>();

            RequireValid(cursor <= data.Length - 4, "Missing shader code length");
            uint codeLengthWord = ReadUInt32(data, cursor);
            cursor += 4;
            RequireValid(codeLengthWord <= (uint)(data.Length - cursor), "Truncated shader code");
            int codeLength = (int)codeLengthWord;
            RequireValid(codeLength >= 1, "Truncated D3D11 code prologue");

            RequireValid(cursor <= data.Length - codeLength, "Truncated shader code");
            // Unity's DXDataHeader v2 adds a 32-byte block after the six-byte header.
            // It also occurs in 201806140 envelopes. Its contents are opaque here;
            // use the declared boundary, not a magic scan, and preserve the prologue.
            int codeHeaderLength = CodeHeaderLength;
            if (serializedVersion == 202012090u)
                Require(data[cursor] == 1 || data[cursor] == 2, "Unsupported 2021 D3D11 header version");
            if (data[cursor] == 2 && (serializedVersion == 201806140u || serializedVersion == 202012090u))
                codeHeaderLength += DxDataHeaderV2ExtensionSizeBytes;
            RequireValid(codeLength >= codeHeaderLength + DxbcContainerHeaderSizeBytes, "Truncated D3D11 code prologue");
            byte[] codeHeader = data.Slice(cursor, codeHeaderLength).ToArray();
            int dxbcOffset = cursor + codeHeaderLength;
            int dxbcLength = codeLength - codeHeaderLength;
            var hasDxbc = data[dxbcOffset] == (byte)'D'
                    && data[dxbcOffset + 1] == (byte)'X'
                    && data[dxbcOffset + 2] == (byte)'B'
                    && data[dxbcOffset + 3] == (byte)'C';
            // These are the D3D11 stage/model tags admitted by the conversion
            // rules. An unknown backend tag is not proof of a DXBC envelope.
            if (programType >= 15 && programType <= 19)
                RequireValid(hasDxbc, "Unsupported D3D11 code envelope");
            else Require(hasDxbc, "Unsupported D3D11 code envelope");
            byte[] dxbc = data.Slice(dxbcOffset, dxbcLength).ToArray();
            RequireValid(ReadUInt32(dxbc, DxbcContainerLengthOffsetBytes) == (uint)dxbc.Length, "DXBC length mismatch");

            int codeEnd = cursor + codeLength;
            cursor = Align4(codeEnd, data.Length, "Truncated shader code padding");
            RequireZeroPadding(data, codeEnd, cursor, "Noncanonical shader code padding");
            byte[] bindings = data.Slice(cursor).ToArray();
            if (serializedVersion == 202012090u) ValidateChannels(bindings);

            return new UnityProgram(
                (int)serializedVersion,
                programType,
                header,
                codeHeader,
                dxbc,
                bindings,
                keywords,
                localKeywords);
        }

        internal byte[] Encode()
        {
            Require(
                Version == 201609010 || Version == 201708220 || Version == 201802150 || Version == 201806140 || Version == 202012090,
                "Unsupported Unity subprogram serialization version");
            RequireValid(Header != null && Header.Length == HeaderLength, "Invalid shader header");
            RequireValid(CodeHeader != null && CodeHeader.Length > 0, "Invalid shader code header");
            if (Version == 202012090)
                Require(CodeHeader[0] == 1 || CodeHeader[0] == 2, "Unsupported 2021 D3D11 header version");
            int codeHeaderLength = CodeHeaderLength;
            if (CodeHeader[0] == 2 && (Version == 201806140 || Version == 202012090))
                codeHeaderLength += DxDataHeaderV2ExtensionSizeBytes;
            RequireValid(CodeHeader.Length == codeHeaderLength, "Invalid shader code header");
            RequireValid(Dxbc != null && Dxbc.Length >= DxbcContainerHeaderSizeBytes, "Invalid DXBC program");
            RequireValid(Bindings != null, "Invalid shader bindings");
            RequireValid(Keywords != null, "Invalid keyword array length");
            RequireLimit(Keywords.Length <= MaximumKeywordCount, "Invalid keyword array length");
            RequireValid(LocalKeywords != null, "Invalid local keyword array length");
            RequireLimit(LocalKeywords.Length <= MaximumKeywordCount, "Invalid local keyword array length");
            RequireValid(
                Version == 201806140 || LocalKeywords.Length == 0,
                "This envelope has no separate local keyword array");
            if (Version == 202012090) ValidateChannels(Bindings);
            RequirePreserved(
                Dxbc[0] == (byte)'D'
                    && Dxbc[1] == (byte)'X'
                    && Dxbc[2] == (byte)'B'
                    && Dxbc[3] == (byte)'C',
                "Unsupported D3D11 code envelope");
            RequireValid(ReadUInt32(Dxbc, DxbcContainerLengthOffsetBytes) == (uint)Dxbc.Length, "DXBC length mismatch");

            long codeLength = (long)CodeHeader.Length + Dxbc.Length;
            RequireLimit(codeLength <= uint.MaxValue, "Shader code is too large");

            // Keywords and code are independently padded to four bytes. Size the
            // envelope once so large DXBC and binding payloads are copied only once.
            long length = HeaderLength + MeasureKeywords(Keywords) + 4 + ((codeLength + 3) & ~3L) + Bindings.Length;
            if (Version == 201806140) length += MeasureKeywords(LocalKeywords);
            RequireLimit(length <= int.MaxValue, "Shader envelope is too large");
            var bytes = new byte[(int)length];
            Header.CopyTo(bytes, 0);
            WriteUInt32(bytes, 0, (uint)Version);
            WriteUInt32(bytes, 4, ProgramType);
            int cursor = HeaderLength;
            WriteKeywords(bytes, ref cursor, Keywords);
            if (Version == 201806140) WriteKeywords(bytes, ref cursor, LocalKeywords);
            WriteUInt32(bytes, cursor, (uint)codeLength);
            cursor += 4;
            CodeHeader.CopyTo(bytes, cursor);
            Dxbc.CopyTo(bytes, cursor + CodeHeader.Length);
            Bindings.CopyTo(bytes, bytes.Length - Bindings.Length);
            return bytes;
        }

        internal bool HasSameHeader(UnityProgram other) => Header.AsSpan().SequenceEqual(other.Header);

        // Variants own their replacement fields. The header and local selectors
        // are immutable throughout validation and encoding.
        internal UnityProgram WithVariant(byte[] dxbc, byte[] bindings, string[] keywords)
            => new UnityProgram(Version, ProgramType, Header, CodeHeader, dxbc, bindings, keywords, LocalKeywords);

        internal byte[] EncodeVariant(byte[] dxbc, string[] keywords)
            => WithVariant(dxbc, Bindings, keywords).Encode();

        internal UnityProgram Clone()
        {
            return new UnityProgram(
                Version,
                ProgramType,
                (byte[])Header.Clone(),
                (byte[])CodeHeader.Clone(),
                (byte[])Dxbc.Clone(),
                (byte[])Bindings.Clone(),
                (string[])Keywords.Clone(),
                (string[])LocalKeywords.Clone());
        }

        private static void ValidateChannels(byte[] data)
        {
            RequireValid(data.Length >= 8, "Truncated 2021 bind-channel data");
            uint count = ReadUInt32(data, 4);
            RequireValid(count <= MaximumVertexChannelCount && data.Length == 8L + count * 8L, "Invalid 2021 bind-channel length");
        }

        internal static byte[] RelocateStereoBindings(byte[] data, bool stereoCamera)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            int cursor = 0;
            List<BindingEdit> edits = new List<BindingEdit>();

            ReadBindingInteger(data, ref cursor, "Truncated vertex binding record"); // source map
            int channels = ReadBindingInteger(data, ref cursor, "Truncated vertex binding record");
            RequireValid(channels >= 0 && channels <= MaximumVertexChannelCount, "Unsupported vertex channel count");
            for (int index = 0; index < channels; index++)
            {
                ReadBindingInteger(data, ref cursor, "Truncated vertex binding record");
                ReadBindingInteger(data, ref cursor, "Truncated vertex binding record");
            }

            int groupCount = ReadBindingInteger(data, ref cursor, "Truncated vertex binding record");
            RequireValid(groupCount >= 0, "Invalid vertex parameter group count");
            Require(groupCount > 0 && groupCount <= 16, "Unsupported vertex parameter group count");
            int viewGroups = 0;
            for (int groupIndex = 0; groupIndex < groupCount; groupIndex++)
            {
                BindingString group = ReadBindingString(data, ref cursor);
                int sizeOffset = cursor;
                int usedSize = ReadBindingInteger(data, ref cursor, "Truncated vertex binding record");
                int parameterCount = ReadBindingInteger(data, ref cursor, "Truncated vertex binding record");
                RequireValid(usedSize >= 0 && parameterCount >= 0, "Invalid vertex parameter count or size");
                Require(parameterCount <= 32, "Unsupported vertex parameter count");
                bool isView = group.Value == "UnityStereoGlobals";
                List<string> viewParameters = new List<string>();
                if (isView)
                {
                    Require(
                        usedSize == 1088 && parameterCount == (stereoCamera ? 2 : 1),
                        "Unexpected legacy stereo buffer layout");
                    AddRenamedString(edits, group);
                    edits.Add(new BindingEdit(sizeOffset, sizeOffset + 4, Int32Bytes(1056)));
                    viewGroups++;
                }

                for (int parameterIndex = 0; parameterIndex < parameterCount; parameterIndex++)
                {
                    BindingString parameter = ReadBindingString(data, ref cursor);
                    int fieldsOffset = cursor;
                    int[] fields = new int[6];
                    for (int fieldIndex = 0; fieldIndex < fields.Length; fieldIndex++)
                    {
                        fields[fieldIndex] = ReadBindingInteger(data, ref cursor, "Truncated vertex binding record");
                    }

                    if (!isView)
                    {
                        continue;
                    }

                    viewParameters.Add(parameter.Value);
                    if (parameter.Value == "unity_StereoWorldSpaceCameraPos")
                    {
                        Require(
                            stereoCamera && FieldsEqual(fields, 0, 1, 3, 0, 2, 1024),
                            "Unexpected legacy stereo camera binding");
                    }
                    else
                    {
                        Require(
                            parameter.Value == "unity_StereoMatrixVP"
                                && FieldsEqual(fields, 0, 4, 4, 1, 2, 384),
                            "Unexpected legacy stereo matrix binding");
                        edits.Add(new BindingEdit(fieldsOffset + 20, fieldsOffset + 24, Int32Bytes(512)));
                    }
                }

                if (isView)
                {
                    Require(
                        viewParameters.Count == (stereoCamera ? 2 : 1)
                            && ContainsExactly(viewParameters, "unity_StereoMatrixVP", stereoCamera ? "unity_StereoWorldSpaceCameraPos" : null),
                        "Duplicate or missing stereo view parameters");
                }

                int structures = ReadBindingInteger(data, ref cursor, "Truncated vertex binding record");
                RequireValid(structures >= 0, "Invalid structured vertex parameter count");
                Require(structures == 0, "Structured vertex parameters are unsupported");
            }

            int bindingCount = ReadBindingInteger(data, ref cursor, "Truncated vertex binding record");
            RequireValid(bindingCount >= 0, "Invalid vertex binding count");
            Require(bindingCount <= 16, "Unsupported vertex binding count");
            int viewBindings = 0;
            for (int bindingIndex = 0; bindingIndex < bindingCount; bindingIndex++)
            {
                BindingString binding = ReadBindingString(data, ref cursor);
                int kind = ReadBindingInteger(data, ref cursor, "Truncated vertex binding record");
                ReadBindingInteger(data, ref cursor, "Truncated vertex binding record");
                ReadBindingInteger(data, ref cursor, "Truncated vertex binding record");
                Require(kind == 1, "Only constant-buffer vertex bindings are supported");
                if (binding.Value == "UnityStereoGlobals")
                {
                    AddRenamedString(edits, binding);
                    viewBindings++;
                }
            }

            RequireValid(cursor == data.Length, "Unexpected trailing stereo binding data");
            Require(
                viewGroups == 1 && viewBindings == 1,
                "Unexpected trailing or missing stereo binding data");

            edits.Sort(delegate(BindingEdit left, BindingEdit right)
            {
                return left.Start.CompareTo(right.Start);
            });
            using (MemoryStream output = new MemoryStream())
            {
                int copiedThrough = 0;
                foreach (BindingEdit edit in edits)
                {
                    RequirePreserved(edit.Start >= copiedThrough && edit.End >= edit.Start, "Overlapping binding edits");
                    output.Write(data, copiedThrough, edit.Start - copiedThrough);
                    output.Write(edit.Replacement, 0, edit.Replacement.Length);
                    copiedThrough = edit.End;
                }

                output.Write(data, copiedThrough, data.Length - copiedThrough);
                return output.ToArray();
            }
        }

        private static string[] ReadKeywordArray(ReadOnlyMemory<byte> source, ref int cursor)
        {
            var data = source.Span;
            RequireValid(cursor <= data.Length - 4, "Truncated keyword array");
            uint countWord = ReadUInt32(data, cursor);
            cursor += 4;
            RequireLimit(countWord <= MaximumKeywordCount, "Invalid keyword array length");
            int count = (int)countWord;
            if (count == 0) return System.Array.Empty<string>();
            // .NET Standard 2.0 has no span overload of Encoding.GetString.
            if (!MemoryMarshal.TryGetArray(source, out var bytes))
                bytes = new ArraySegment<byte>(source.ToArray());
            string[] keywords = new string[count];
            for (int index = 0; index < count; index++)
            {
                RequireValid(cursor <= data.Length - 4, "Truncated keyword string");
                uint sizeWord = ReadUInt32(data, cursor);
                cursor += 4;
                RequireValid(sizeWord <= (uint)(data.Length - cursor), "Truncated keyword string data");
                int size = (int)sizeWord;
                try
                {
                    keywords[index] = StrictUtf8.GetString(bytes.Array, bytes.Offset + cursor, size);
                }
                catch (DecoderFallbackException)
                {
                    throw new ShaderValidationException("Invalid UTF-8 in shader keyword");
                }

                int stringEnd = cursor + size;
                cursor = Align4(stringEnd, data.Length, "Truncated keyword string padding");
                RequireZeroPadding(data, stringEnd, cursor, "Noncanonical keyword string padding");
            }

            return keywords;
        }

        private static long MeasureKeywords(string[] keywords)
        {
            long length = 4;
            try
            {
                foreach (var keyword in keywords)
                {
                    RequireValid(keyword != null, "Invalid null shader keyword");
                    length += 4 + ((StrictUtf8.GetByteCount(keyword) + 3L) & ~3L);
                }
            }
            catch (EncoderFallbackException)
            {
                throw new ShaderValidationException("Invalid UTF-8 in shader keyword");
            }
            return length;
        }

        private static void WriteKeywords(byte[] bytes, ref int cursor, string[] keywords)
        {
            WriteUInt32(bytes, cursor, (uint)keywords.Length);
            cursor += 4;
            foreach (var keyword in keywords)
            {
                int size = StrictUtf8.GetBytes(keyword, 0, keyword.Length, bytes, cursor + 4);
                WriteUInt32(bytes, cursor, (uint)size);
                cursor += 4 + ((size + 3) & ~3);
            }
        }

        private static int ReadBindingInteger(byte[] data, ref int cursor, string error)
        {
            RequireValid(cursor <= data.Length - 4, error);
            int value = unchecked((int)ReadUInt32(data, cursor));
            cursor += 4;
            return value;
        }

        private static BindingString ReadBindingString(byte[] data, ref int cursor)
        {
            int start = cursor;
            int size = ReadBindingInteger(data, ref cursor, "Truncated vertex binding record");
            RequireValid(size >= 0 && size <= data.Length - cursor, "Invalid binding name length");
            string value;
            try
            {
                value = StrictUtf8.GetString(data, cursor, size);
            }
            catch (DecoderFallbackException)
            {
                throw new ShaderValidationException("Invalid UTF-8 in vertex binding name");
            }

            cursor = Align4(cursor + size, data.Length, "Truncated vertex binding name padding");
            return new BindingString(value, start, cursor);
        }

        private static void AddRenamedString(List<BindingEdit> edits, BindingString value)
        {
            byte[] encoded = StrictUtf8.GetBytes("UnityStereoViewBuffer");
            using (MemoryStream replacement = new MemoryStream())
            {
                WriteInt32(replacement, encoded.Length);
                replacement.Write(encoded, 0, encoded.Length);
                WritePadding(replacement);
                edits.Add(new BindingEdit(value.Start, value.End, replacement.ToArray()));
            }
        }

        private static bool FieldsEqual(int[] fields, int a, int b, int c, int d, int e, int f)
        {
            return fields[0] == a
                && fields[1] == b
                && fields[2] == c
                && fields[3] == d
                && fields[4] == e
                && fields[5] == f;
        }

        private static bool ContainsExactly(List<string> values, string first, string second)
        {
            if (second == null)
            {
                return values.Count == 1 && values[0] == first;
            }

            return values.Count == 2
                && ((values[0] == first && values[1] == second)
                    || (values[0] == second && values[1] == first));
        }

        private static int Align4(int value, int limit, string error)
        {
            long aligned = ((long)value + 3L) & ~3L;
            RequireValid(aligned <= limit, error);
            return (int)aligned;
        }

        private static void RequireZeroPadding(ReadOnlySpan<byte> data, int start, int end, string error)
        {
            for (int index = start; index < end; index++)
            {
                RequirePreserved(data[index] == 0, error);
            }
        }

        private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset)
        {
            return (uint)data[offset]
                | ((uint)data[offset + 1] << 8)
                | ((uint)data[offset + 2] << 16)
                | ((uint)data[offset + 3] << 24);
        }

        private static void WriteUInt32(byte[] data, int offset, uint value)
        {
            data[offset] = (byte)value;
            data[offset + 1] = (byte)(value >> 8);
            data[offset + 2] = (byte)(value >> 16);
            data[offset + 3] = (byte)(value >> 24);
        }

        private static void WriteUInt32(Stream output, uint value)
        {
            output.WriteByte((byte)value);
            output.WriteByte((byte)(value >> 8));
            output.WriteByte((byte)(value >> 16));
            output.WriteByte((byte)(value >> 24));
        }

        private static void WriteInt32(Stream output, int value)
        {
            WriteUInt32(output, unchecked((uint)value));
        }

        private static byte[] Int32Bytes(int value)
        {
            byte[] bytes = new byte[4];
            WriteUInt32(bytes, 0, unchecked((uint)value));
            return bytes;
        }

        private static void WritePadding(Stream output)
        {
            int padding = (int)((4 - (output.Position & 3)) & 3);
            for (int index = 0; index < padding; index++)
            {
                output.WriteByte(0);
            }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
            {
                throw new UnsupportedShaderException(message);
            }
        }

        private sealed class BindingString
        {
            internal readonly string Value;
            internal readonly int Start;
            internal readonly int End;

            internal BindingString(string value, int start, int end)
            {
                Value = value;
                Start = start;
                End = end;
            }
        }

        private sealed class BindingEdit
        {
            internal readonly int Start;
            internal readonly int End;
            internal readonly byte[] Replacement;

            internal BindingEdit(int start, int end, byte[] replacement)
            {
                Start = start;
                End = end;
                Replacement = replacement;
            }
        }
    }

    internal static class UnityProgramTable
    {
        // Converter budgets, not Unity engine limits. Qualified 2019.4 originals
        // have a larger input profile, but appended output still fits the same cap.
        internal const int MaximumInputProgramCount = 1024;
        internal const int Maximum2019_4InputProgramCount = 2048;
        internal const int MaximumOutputProgramCount = 2048;
        // Validation only. These original programs are never appended to or scheduled.
        internal const int MaximumPreservedProgramCount = 8192;
        internal const int MaximumDecompressedLength = 64 * 1024 * 1024;

        // Only compression scratch is pooled. Decoded bytes back the views
        // and remain owned for as long as a reader holds any program.
        private const int MaximumPooledEncodeBytes = 4 * 1024 * 1024;
        private static readonly ArrayPool<byte> EncodeScratch = ArrayPool<byte>.Create(MaximumPooledEncodeBytes, 1);

        internal static List<byte[]> Decode(byte[] compressed, int decompressedLength, int entrySize, bool converted = false, bool allowEmpty = false,
            int maximumInputCount = MaximumInputProgramCount)
        {
            if (compressed == null)
            {
                throw new ArgumentNullException(nameof(compressed));
            }
            return DecodeSegment(compressed, 0, compressed.Length, decompressedLength, entrySize, converted, allowEmpty, maximumInputCount).AsArrays();
        }

        internal static ProgramEntries DecodeSegment(byte[] compressed, int offset, int size, int decompressedLength,
            int entrySize, bool converted, bool allowEmpty, int maximumInputCount)
        {
            RequireEntrySize(entrySize);
            RequireValid(maximumInputCount == MaximumInputProgramCount || maximumInputCount == Maximum2019_4InputProgramCount
                || !converted && maximumInputCount == MaximumPreservedProgramCount,
                "Invalid shader input-count profile");
            RequireValid(decompressedLength >= 4, "Invalid shader program table length");
            RequireLimit(decompressedLength <= MaximumDecompressedLength, "Invalid shader program table length");

            byte[] raw = new byte[decompressedLength];
            int decodedLength;
            try
            {
                decodedLength = LZ4Codec.Decode(compressed, offset, size, raw, 0, decompressedLength);
            }
            catch (Exception error) when (error is ArgumentException || error is IndexOutOfRangeException || error is InvalidOperationException)
            {
                throw new ShaderValidationException("Invalid compressed shader program table");
            }
            RequireValid(decodedLength == decompressedLength, "Shader program table length mismatch");
            return ReadEntries(raw, entrySize, converted, allowEmpty, maximumInputCount);
        }

        private static ProgramEntries ReadEntries(byte[] raw, int entrySize, bool converted, bool allowEmpty, int maximumInputCount)
        {
            int length = raw.Length;
            uint countWord = ReadUInt32(raw, 0);
            var maximumCount = converted ? MaximumOutputProgramCount : maximumInputCount;
            RequireValid(countWord > 0 || (allowEmpty && length == 4), "Invalid shader program table");
            RequireLimit(countWord <= maximumCount, converted
                ? "Shader output program count exceeds converter budget"
                : "Shader input program count exceeds converter budget");
            int count = (int)countWord;
            long tableEnd = 4L + (long)count * entrySize;
            RequireValid(tableEnd <= length, "Invalid shader program table");

            var programs = new ReadOnlyMemory<byte>[count];
            var ranges = new ProgramRange[count];
            long programBytes = 0;
            for (int index = 0; index < count; index++)
            {
                int recordOffset = 4 + index * entrySize;
                uint startWord = ReadUInt32(raw, recordOffset);
                uint sizeWord = ReadUInt32(raw, recordOffset + 4);
                uint segmentWord = entrySize == 12 ? ReadUInt32(raw, recordOffset + 8) : 0;
                long end = (long)startWord + sizeWord;
                // Decode is called only after the enclosing metadata establishes
                // one blob segment. A nonzero reference cannot name that segment.
                RequireValid(segmentWord == 0, "Shader program range is invalid");
                RequireValid(
                    startWord >= tableEnd && end <= length,
                    "Shader program range is invalid");

                int start = (int)startWord;
                int size = (int)sizeWord;
                ranges[index] = new ProgramRange(start, (int)end);
                programs[index] = raw.AsMemory(start, size);
                programBytes += size;
            }

            System.Array.Sort(ranges, static (left, right) =>
            {
                int startOrder = left.Start.CompareTo(right.Start);
                return startOrder != 0 ? startOrder : left.End.CompareTo(right.End);
            });
            for (int index = 1; index < ranges.Length; index++)
            {
                RequireValid(ranges[index - 1].End <= ranges[index].Start, "Overlapping shader subprograms");
            }

            // Retain at most the directory and alignment overhead of a dense
            // table. A sparse table can otherwise pin up to 64 MiB of unused
            // bytes in the rewrite until bundle verification finishes.
            if (length - programBytes > tableEnd + 3L * count)
            {
                var compact = new byte[(int)programBytes];
                int cursor = 0;
                for (int index = 0; index < count; index++)
                {
                    var program = programs[index];
                    program.Span.CopyTo(compact.AsSpan(cursor));
                    programs[index] = compact.AsMemory(cursor, program.Length);
                    cursor += program.Length;
                }
            }
            return new ProgramEntries(programs);
        }

        internal static ProgramBlob Encode(IReadOnlyList<byte[]> programs, int entrySize)
            => CompressOwned(BuildUncompressed(programs, entrySize), ShaderProgramCompressionCache.Current);

        internal static byte[] BuildUncompressed(IReadOnlyList<byte[]> programs, int entrySize)
            => BuildUncompressedViews(new ProgramEntries(programs), entrySize);

        internal static byte[] BuildUncompressedViews(IReadOnlyList<ReadOnlyMemory<byte>> programs, int entrySize)
        {
            int totalLength = MeasureViews(programs, entrySize);
            byte[] raw = new byte[totalLength];
            WriteUInt32(raw, 0, (uint)programs.Count);
            int cursor = 4 + programs.Count * entrySize;
            for (int index = 0; index < programs.Count; index++)
            {
                cursor = (cursor + 3) & ~3;
                var program = programs[index].Span;
                int recordOffset = 4 + index * entrySize;
                WriteUInt32(raw, recordOffset, (uint)cursor);
                WriteUInt32(raw, recordOffset + 4, (uint)program.Length);
                if (entrySize == 12) WriteUInt32(raw, recordOffset + 8, 0);
                program.CopyTo(raw.AsSpan(cursor));
                cursor += program.Length;
            }
            return raw;
        }

        // The caller relinquishes the freshly serialized table. Only the packed result escapes.
        internal static ProgramBlob CompressOwned(byte[] raw, ShaderProgramCompressionCache cache)
        {
            if (cache != null && cache.TryGet(raw, out var cached)) return cached;
            var result = Compress(raw);
            cache?.Remember(raw, result.Compressed);
            return result;
        }

        private static ProgramBlob Compress(byte[] raw)
        {
            int maximumCompressedLength = LZ4Codec.MaximumOutputSize(raw.Length);
            RequireLimit(maximumCompressedLength > 0, "Unable to size compressed shader program table");
            bool pooled = maximumCompressedLength <= MaximumPooledEncodeBytes;
            var scratch = pooled ? EncodeScratch.Rent(maximumCompressedLength) : new byte[maximumCompressedLength];
            try
            {
                int size = LZ4Codec.Encode(raw, 0, raw.Length, scratch, 0, maximumCompressedLength, LZ4Level.L09_HC);
                if (size <= 0 || size > maximumCompressedLength)
                    throw new InvalidOperationException("LZ4 failed to encode the shader program table");
                return new ProgramBlob(CopyRange(scratch, 0, size), raw.Length);
            }
            finally
            {
                if (pooled) EncodeScratch.Return(scratch);
            }
        }

        // Measure before allocation so the enclosing multi-platform layout can apply
        // its aggregate byte budget, not just this table's local byte budget.
        internal static int Measure(IReadOnlyList<byte[]> programs, int entrySize)
            => MeasureViews(new ProgramEntries(programs), entrySize);

        internal static int MeasureViews(IReadOnlyList<ReadOnlyMemory<byte>> programs, int entrySize)
        {
            if (programs == null) throw new ArgumentNullException(nameof(programs));

            RequireEntrySize(entrySize);
            RequireValid(programs.Count > 0, "Invalid shader program count");
            RequireLimit(programs.Count <= MaximumOutputProgramCount, "Invalid shader program count");

            long totalLength = 4L + (long)programs.Count * entrySize;
            for (int index = 0; index < programs.Count; index++)
            {
                var program = programs[index];
                RequireValid(!program.Equals(default(ReadOnlyMemory<byte>)), "Invalid null shader program");
                totalLength = (totalLength + 3L) & ~3L;
                totalLength += program.Length;
                RequireLimit(totalLength <= MaximumDecompressedLength, "Shader program table exceeds the supported size");
            }

            return (int)totalLength;
        }

        private static byte[] CopyRange(byte[] data, int offset, int length)
        {
            byte[] copy = new byte[length];
            System.Array.Copy(data, offset, copy, 0, length);
            return copy;
        }

        private static uint ReadUInt32(byte[] data, int offset)
        {
            return (uint)data[offset]
                | ((uint)data[offset + 1] << 8)
                | ((uint)data[offset + 2] << 16)
                | ((uint)data[offset + 3] << 24);
        }

        private static void WriteUInt32(byte[] data, int offset, uint value)
        {
            data[offset] = (byte)value;
            data[offset + 1] = (byte)(value >> 8);
            data[offset + 2] = (byte)(value >> 16);
            data[offset + 3] = (byte)(value >> 24);
        }

        private static void RequireEntrySize(int entrySize)
        {
            Require(entrySize == 8 || entrySize == 12, "Unsupported shader program table entry size");
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
            {
                throw new UnsupportedShaderException(message);
            }
        }

        private readonly struct ProgramRange
        {
            internal readonly int Start;
            internal readonly int End;

            internal ProgramRange(int start, int end)
            {
                Start = start;
                End = end;
            }
        }
    }

    internal sealed class ProgramEntries : IReadOnlyList<ReadOnlyMemory<byte>>
    {
        // Publish the legacy list in one swap so readers can hold either
        // complete representation and the previous backing can be collected.
        private object source;

        internal ProgramEntries(IReadOnlyList<byte[]> programs)
            => source = programs ?? throw new ArgumentNullException(nameof(programs));

        internal ProgramEntries(IReadOnlyList<ReadOnlyMemory<byte>> programs)
            => source = programs ?? throw new ArgumentNullException(nameof(programs));

        public int Count
        {
            get
            {
                var entries = Volatile.Read(ref source);
                return entries is IReadOnlyList<byte[]> arrays ? arrays.Count : ((IReadOnlyList<ReadOnlyMemory<byte>>)entries).Count;
            }
        }
        public ReadOnlyMemory<byte> this[int index]
        {
            get
            {
                var entries = Volatile.Read(ref source);
                return entries is IReadOnlyList<byte[]> arrays ? arrays[index] : ((IReadOnlyList<ReadOnlyMemory<byte>>)entries)[index];
            }
        }

        // Legacy callers can edit their program list. Make that list the source
        // for future accesses after exposing it, and keep previously acquired
        // read-only views alive through their backing arrays.
        internal List<byte[]> AsArrays()
        {
            var entries = Volatile.Read(ref source);
            if (entries is List<byte[]> existing) return existing;
            if (entries is IReadOnlyList<byte[]> arrays) return new List<byte[]>(arrays);
            var views = (IReadOnlyList<ReadOnlyMemory<byte>>)entries;
            var copies = new List<byte[]>(views.Count);
            for (int i = 0; i < views.Count; i++) copies.Add(views[i].ToArray());
            var prior = Interlocked.CompareExchange(ref source, copies, entries);
            return ReferenceEquals(prior, entries) ? copies : (List<byte[]>)prior;
        }

        public IEnumerator<ReadOnlyMemory<byte>> GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return this[i];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal sealed class ProgramBlob
    {
        internal readonly byte[] Compressed;
        internal readonly int DecompressedLength;

        internal ProgramBlob(byte[] compressed, int decompressedLength)
        {
            Compressed = compressed;
            DecompressedLength = decompressedLength;
        }
    }
}
