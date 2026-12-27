using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using AssetsTools.NET;

namespace ShaderConversion.Unity
{
    // Each read retains the parsers' existing per-call ownership: tables are
    // decoded afresh, and parsed envelopes copy their buffers from the input.
    // Callers may edit their own envelope or write through its tree-owned layout;
    // neither parser caches or shares mutable program state between reads.
    internal static class ShaderMetadataAccess
    {
        private const string DefaultFailure = "Exact shader metadata/program proof failed: ";

        internal static ShaderProgramLayout ReadLayout(AssetTypeValueField tree, int entrySize, string version = null,
            bool converted = false, bool allowEmpty = false, string failureContext = DefaultFailure, bool includeReason = true)
        {
            try { return ShaderProgramLayout.Read(tree, entrySize, version, converted, allowEmpty); }
            catch (Exception error) when (failureContext != null) { throw Failure(error, failureContext, includeReason); }
        }

        internal static UnityProgram ParseProgram(byte[] bytes, string failureContext = DefaultFailure, bool includeReason = true)
        {
            try { return UnityProgram.Parse(bytes); }
            catch (Exception error) when (failureContext != null) { throw Failure(error, failureContext, includeReason); }
        }

        // Replay callers retain their existing invocation-error contracts while
        // these operations now bind to the exact methods at compile time.
        internal static UnityProgram ParseProgramInvocation(byte[] bytes)
        {
            try { return UnityProgram.Parse(bytes); }
            catch (Exception error) { throw new TargetInvocationException(error); }
        }

        internal static byte[] EncodeProgram(UnityProgram program)
        {
            try { return program.Encode(); }
            catch (Exception error) { throw new TargetInvocationException(error); }
        }

        internal static void WritePrograms(ShaderProgramLayout layout, IReadOnlyList<byte[]> programs)
        {
            try { layout.Write(programs); }
            catch (Exception error) { throw new TargetInvocationException(error); }
        }

        internal static IEnumerable<AssetTypeValueField> TargetRecords(ShaderProgramLayout layout, AssetTypeValueField pass, string stage)
        {
            try { return layout.TargetRecords(pass, stage); }
            catch (Exception error) { throw new TargetInvocationException(error); }
        }

        private static InvalidDataException Failure(Exception error, string context, bool includeReason)
            => new InvalidDataException(context + (includeReason ? error.Message : ""), error);
    }
}
