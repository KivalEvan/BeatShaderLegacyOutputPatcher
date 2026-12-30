using ShaderConversion;
using ShaderConversion.Experimental.OriginalDependencies;
using System.Buffers.Binary;
using System.Collections;
using System.Reflection;
using static TestSupport;

internal static class GraphRegressions
{
    private static readonly System.Reflection.MethodInfo Discover = typeof(BundleConverter).Assembly
        .GetType("ShaderConversion.Experimental.OriginalDependencies.OriginalShaderObjectReachability", true)!
        .GetMethod("Discover", All)!;

    internal static void Run(Action<string, Action> run)
    {
        run("Shared Material reaches its shared Shader", () =>
            Equal(Reach([("consumer", 1)], [Pointer("consumer", 1, "shared", 2), Pointer("shared", 2, "shared", 3, 48)]), ("shared", 3)));
        run("Deeper resolved object chain reaches Shader", () =>
            Equal(Reach([("c", 1)], [Pointer("c", 1, "s", 2), Pointer("s", 2, "s", 3), Pointer("s", 3, "s", 4, 48)]), ("s", 4)));
        run("Signed IDs and member identities remain distinct", () =>
            Equal(Reach([("c", -1)], [Pointer("c", -1, "a", -2, 48), Pointer("c", -1, "b", -2, 48)]), ("a", -2), ("b", -2)));
        run("Font closure stays outside ordinary discovery", () =>
            Equal(Reach([("c", 1)], [Pointer("c", 1, "s", 2), Pointer("s", 2, "s", 3, 48)], [("s", 2)])));
        run("Retention-only preload does not select a Shader", () =>
            Equal(Reach([("c", 1)], [Pointer("c", 1, "s", 2, 48, true), Pointer("c", 1, "s", 3, 48)]), ("s", 3)));
        run("Cycles and repeated pointers terminate without unrelated owners", () =>
            Equal(Reach([("c", 1), ("c", 1)], [Pointer("c", 1, "s", 2), Pointer("s", 2, "c", 1),
                Pointer("s", 2, "s", 3, 48), Pointer("s", 2, "s", 3, 48), Pointer("other", 9, "other", 10, 48)]), ("s", 3)));
        run("Discovery preserves cancellation", () =>
        {
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            var error = Catch(() => Reach([("c", 1)], [Pointer("c", 1, "s", 2, 48)], token: cancellation.Token));
            Check(error is OperationCanceledException, "Cancellation must propagate without becoming unsupported.");
        });
        run("UnityFS stores an equal-size LZ4 block as raw bytes for the player", () =>
        {
            // Each literal run and zero tail encodes to exactly its input length with the selected codec.
            foreach (var (words, tail, highCompression) in new[] { (769, 15, false), (270, 13, true) })
            {
                byte[] data = new byte[words * 2 + tail];
                for (int i = 0; i < words; i++)
                    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2), (ushort)i);
                using var input = new MemoryStream(data);
                using var output = new MemoryStream();
                var blocks = new AssetsTools.NET.AssetBundleBlockInfo[1];
                Invoke(typeof(BundleScriptStripper).GetMethod("WriteArchiveBlocks", All)!, null,
                    input, output, blocks, 128 * 1024, CancellationToken.None, highCompression);
                Check(blocks[0].Flags == 0 && blocks[0].CompressedSize == data.Length &&
                    blocks[0].DecompressedSize == data.Length && output.ToArray().SequenceEqual(data),
                    "Unity treats equal-size storage as raw even if the directory declares compression.");
            }
        });
        run("UnityFS content CRC follows physical member ranges across block boundaries", () =>
        {
            byte[] archive = BuildPaddedChecksumArchive();
            const uint expected = 0xcbf43926; // IEEE CRC-32 of "123456789".
            Check(BundleContentChecksum.ComputeCrc32(archive) == expected, "CRC included gaps or used directory order.");
            Check(Catch(() => BundleContentChecksum.ComputeCrc32(archive, maximumExpandedBytes: 10)) is InvalidDataException,
                "CRC must honor the expanded block limit, including padding.");
        });
        run("Owned UnityFS decode checks source CRC and retains directory member bytes", () =>
        {
            byte[] archive = BuildPaddedChecksumArchive();
            const uint expected = 0xcbf43926;
            var readerType = typeof(BundleConverter).Assembly
                .GetType("ShaderConversion.Experimental.OriginalDependencies.OriginalConversionArchiveReader", true)!;
            var read = readerType.GetMethod("ReadWithContentCrc32", All)!;
            var reader = read.Invoke(null, [archive, 11, 2, expected, CancellationToken.None])!;
            var members = (IList)readerType.GetField("Members", All)!.GetValue(reader)!;
            var memberType = members[0]!.GetType();
            byte[] MemberBytes(int index) => (byte[])memberType.GetField("Bytes", All)!.GetValue(members[index])!;
            Check(members.Count == 2 && MemberBytes(0).AsSpan().SequenceEqual("56789"u8)
                && MemberBytes(1).AsSpan().SequenceEqual("1234"u8), "Combined decode did not retain exact bytes in directory order.");
            Check(Catch(() => read.Invoke(null, [archive, 11, 2, expected + 1, CancellationToken.None]))
                is TargetInvocationException { InnerException: InvalidDataException }, "A wrong source CRC admitted the detached members.");
        });
    }

    private static byte[] BuildPaddedChecksumArchive()
    {
        using var directory = new MemoryStream();
        Write(directory, 0, 8); Write(directory, 0, 8);
        Write(directory, 2, 4);
        Write(directory, 3, 4); Write(directory, 3, 4); Write(directory, 0, 2);
        Write(directory, 8, 4); Write(directory, 8, 4); Write(directory, 0, 2);
        Write(directory, 2, 4);
        Write(directory, 6, 8); Write(directory, 5, 8); Write(directory, 0, 4); directory.Write("second\0"u8);
        Write(directory, 1, 8); Write(directory, 4, 8); Write(directory, 0, 4); directory.Write("first\0"u8);
        using var archive = new MemoryStream();
        archive.Write("UnityFS\0"u8); Write(archive, 6, 4); archive.Write("5.x.x\0"u8); archive.Write("2021.3.0f1\0"u8);
        int sizePosition = (int)archive.Position;
        Write(archive, 0, 8); Write(archive, directory.Length, 4); Write(archive, directory.Length, 4); Write(archive, 64, 4);
        directory.WriteTo(archive); archive.Write("X1234Y56789"u8);
        byte[] result = archive.ToArray();
        BinaryPrimitives.WriteInt64BigEndian(result.AsSpan(sizePosition), result.Length);
        return result;
    }

    private static void Write(Stream stream, long value, int size)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, value);
        stream.Write(bytes[(8 - size)..]);
    }

    private static OriginalGraphPointerOccurrence Pointer(string member, long owner, string targetMember, long target,
        int targetClass = 21, bool preload = false)
    {
        var result = new OriginalGraphPointerOccurrence();
        void Set(string name, object value) => typeof(OriginalGraphPointerOccurrence).GetProperty(name)!.SetValue(result, value);
        Set(nameof(result.SourceMemberId), member); Set(nameof(result.OwnerPathId), owner);
        Set(nameof(result.TargetMemberId), targetMember); Set(nameof(result.PathId), target);
        Set(nameof(result.TargetClassId), targetClass); Set(nameof(result.RetentionOnlyPreload), preload);
        return result;
    }

    private static (string, long)[] Reach((string, long)[] roots, OriginalGraphPointerOccurrence[] pointers,
        (string, long)[]? fonts = null, CancellationToken token = default)
        => ((IEnumerable<OriginalGraphPointerOccurrence>)Invoke(Discover, null, roots, pointers,
            new HashSet<(string, long)>(fonts ?? []), token)!).Where(p => p.TargetClassId == 48)
            .Select(p => (p.TargetMemberId, p.PathId)).ToArray();

    private static void Equal((string, long)[] actual, params (string, long)[] expected)
        => Check(actual.SequenceEqual(expected), $"Expected [{string.Join(",", expected)}], got [{string.Join(",", actual)}].");
}
