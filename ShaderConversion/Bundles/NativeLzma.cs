using System;
using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using ShaderConversion.Core;

namespace ShaderConversion
{
    // Unity supplies the expanded length separately from the five LZMA properties.
    // Feed liblzma a .lzma header and bounded chunks, without staging either entire block.
    internal static class NativeLzma
    {
        private const string Library = "liblzma";
        private const DllImportSearchPath SearchPath = DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories;
        private const int ChunkSize = 64 * 1024;
        private const int HeaderSize = 13;
        private const uint MaxDictionary = 64 * 1024 * 1024;
        private const ulong MemoryLimit = MaxDictionary + 1024 * 1024;
        private const int StreamEnd = 1;
        private const int Run = 0, Finish = 3;

        // liblzma 5's 64-bit lzma_stream. The library owns the remaining fields,
        // including its allocator, decoder state and ABI-reserved slots.
        [StructLayout(LayoutKind.Sequential, Size = 136)]
        private struct Decoder
        {
            internal IntPtr Input;
            internal ulong AvailableInput, TotalInput;
            internal IntPtr Output;
            internal ulong AvailableOutput, TotalOutput;
        }

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(SearchPath)]
        private static extern uint lzma_version_number();

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(SearchPath)]
        private static extern int lzma_alone_decoder(ref Decoder decoder, ulong memoryLimit);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(SearchPath)]
        private static extern int lzma_code(ref Decoder decoder, int action);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(SearchPath)]
        private static extern void lzma_end(ref Decoder decoder);

        internal static readonly bool Available = Probe();

        private static bool Probe()
        {
            if (IntPtr.Size != 8 || (AppContext.TryGetSwitch("BSLOP.DisableNativeLzma", out bool disabled) && disabled))
                return false;
            try
            {
                if (lzma_version_number() / 10_000_000 != 5) return false;
                // Some builds omit the legacy .lzma decoder. Resolve the complete API
                // before reading an input or committing to the native path.
                var decoder = new Decoder();
                if (lzma_alone_decoder(ref decoder, MemoryLimit) != 0) return false;
                try { return lzma_code(ref decoder, Run) == 0; }
                finally { lzma_end(ref decoder); }
            }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
            catch (BadImageFormatException) { return false; }
        }

        // A false result leaves both streams untouched. Never retry corrupt native input.
        internal static bool TryDecode(Stream input, long packed, Stream output, long expanded, CancellationToken token)
        {
            if (!Available || packed < 10 || expanded <= 0) return false;
            token.ThrowIfCancellationRequested();
            var buffer = ArrayPool<byte>.Shared.Rent(2 * ChunkSize);
            try
            {
                long start = input.Position;
                ReadExactly(input, buffer, 5);
                int properties = buffer[0];
                uint dictionary = (uint)(buffer[1] | buffer[2] << 8 | buffer[3] << 16 | buffer[4] << 24);
                if (properties >= 225 || properties % 9 + properties / 9 % 5 > 4 || dictionary > MaxDictionary)
                {
                    input.Position = start;
                    return false;
                }
                for (int i = 0; i < 8; i++) buffer[5 + i] = (byte)(expanded >> (8 * i));
                var decoder = new Decoder();
                var pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
                try
                {
                    int status = lzma_alone_decoder(ref decoder, MemoryLimit);
                    if (status != 0) throw new InvalidDataException("Cannot initialize LZMA decoder: " + status);
                    var address = pin.AddrOfPinnedObject();
                    decoder.Input = address;
                    decoder.AvailableInput = HeaderSize;
                    long remaining = packed - 5;
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        if (decoder.AvailableInput == 0 && remaining > 0)
                        {
                            int count = (int)Math.Min(remaining, ChunkSize);
                            ReadExactly(input, buffer, count);
                            remaining -= count;
                            decoder.Input = address;
                            decoder.AvailableInput = (ulong)count;
                        }
                        decoder.Output = IntPtr.Add(address, ChunkSize);
                        decoder.AvailableOutput = ChunkSize;
                        status = lzma_code(ref decoder, remaining == 0 ? Finish : Run);
                        if (status != 0 && status != StreamEnd)
                            throw new InvalidDataException("Invalid LZMA block: " + status);
                        int written = ChunkSize - (int)decoder.AvailableOutput;
                        if (written != 0) output.Write(buffer, ChunkSize, written);
                        if (status == StreamEnd) break;
                    }
                    if (decoder.TotalOutput != (ulong)expanded || decoder.TotalInput != (ulong)(packed - 5 + HeaderSize))
                        throw new InvalidDataException("LZMA block length mismatch.");
                    ConversionMeasurements.Add("decompression.lzma.native-blocks");
                    return true;
                }
                finally
                {
                    lzma_end(ref decoder);
                    pin.Free();
                }
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }

        private static void ReadExactly(Stream input, byte[] buffer, int count)
        {
            int offset = 0;
            while (count > 0)
            {
                int n = input.Read(buffer, offset, count);
                if (n == 0) throw new EndOfStreamException("Truncated LZMA block.");
                offset += n;
                count -= n;
            }
        }
    }
}
