using System.Reflection;
using System.Text;
using ShaderConversion;
using ShaderConversion.Experimental.OriginalDependencies;
using static TestSupport;

internal static class OwnedPreservationRegressions
{
    private static readonly Type Prepared = typeof(BundleConverter).Assembly
        .GetType("ShaderConversion.Experimental.OriginalDependencies.PreparedSerializedFile", true)!;
    private static readonly ConstructorInfo Create = Prepared.GetConstructors(All).Single();
    private static readonly MethodInfo Copy = Prepared.GetMethod("CopyWithEdits", All)!;
    private static readonly MethodInfo Adopt = Prepared.GetMethod("VerifyAndAdoptEdits", All)!;

    internal static void Run(Action<string, Action> run)
    {
        run("Owned member adoption retains the exact canonical candidate", () =>
        {
            using var original = Open(Fixture());
            byte[] source = Raw(original); var before = (byte[])source.Clone();
            var payloads = Payloads();
            byte[] canonical = Edit(Copy, original, payloads);
            var preserved = (byte[])canonical.Clone();
            byte[] adopted = Edit(Adopt, original, payloads, canonical);
            Check(ReferenceEquals(canonical, adopted), "Adoption replaced its verified candidate owner.");
            Check(adopted.SequenceEqual(preserved) && source.SequenceEqual(before), "Adoption changed candidate or original bytes.");
            using var reopened = Open(adopted);
            Prepared.GetMethod("ScanReferences", All)!.Invoke(reopened, [new OriginalDependencyPackageLimits(), CancellationToken.None]);
        });
        run("Owned member adoption rejects a changed metadata byte", () => RejectMutation((bytes, original) => bytes[48] ^= 1));
        run("Owned member adoption rejects a changed finalized object offset", () => RejectMutation((bytes, original) =>
        {
            object row = ((System.Collections.IList)Prepared.GetField("Objects", All)!.GetValue(original)!)[1]!;
            int table = (int)row.GetType().GetField("TableOffset", All)!.GetValue(row)!;
            bytes[table + 8] ^= 8;
        }));
        run("Owned member adoption rejects a changed converted payload", () => RejectMutation((bytes, original) => bytes[DataOffset(original) + 5] ^= 1));
        run("Owned member adoption rejects a changed original gap", () => RejectMutation((bytes, original) => bytes[DataOffset(original) + Payloads()[1].Length] ^= 1));
        run("Owned member adoption rejects nonzero inserted alignment", () => RejectMutation((bytes, original) => bytes[DataOffset(original) + 19] = 1));
        run("Owned member adoption rejects a changed original tail", () => RejectMutation((bytes, original) => bytes[^1] ^= 1));
        run("Owned member adoption rejects a truncated canonical member", () =>
        {
            using var original = Open(Fixture()); var payloads = Payloads();
            byte[] candidate = Edit(Copy, original, payloads);
            Invalid(() => Edit(Adopt, original, payloads, candidate[..^1]));
        });
        run("Owned preservation keeps cancellation before inspecting a candidate", () =>
        {
            var archive = typeof(BundleConverter).Assembly.GetType("ShaderConversion.Experimental.OriginalDependencies.OriginalUnityFsArchive", true)!;
            Type member = archive.GetNestedType("Member", All)!;
            object Members(bool populated = false)
            {
                var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(member))!;
                if (populated) list.Add(Invoke(member.GetConstructors(All).Single(c => c.GetParameters().Length == 3), null, "member", 4u, Array.Empty<byte>()));
                return list;
            }
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            var assembly = typeof(BundleConverter).Assembly;
            var import = assembly.GetType("ShaderConversion.Experimental.OriginalDependencies.OriginalConversionPreservation", true)!.GetMethod("ImportOwned", All)!;
            object result = Invoke(assembly.GetType("ShaderConversion.Experimental.OriginalDependencies.OriginalDependencyConverter", true)!.GetMethod("EmptyResult", All)!, null)!;
            var error = Catch(() => Invoke(import, null, Members(true), Members(true), OriginalArchiveRole.Consumer,
                Array.Empty<ShaderConversionReport>(), new List<OriginalConversionMemberRecord>(), Members(),
                result, new OriginalDependencyConversionOptions(), 1024, cancellation.Token, null));
            Check(error is OperationCanceledException, "Owned preservation swallowed or reclassified cancellation.");
        });
    }

    private static void RejectMutation(Action<byte[], object> mutate)
    {
        using var original = Open(Fixture()); var payloads = Payloads();
        byte[] candidate = Edit(Copy, original, payloads); mutate(candidate, original);
        byte[] source = (byte[])Raw(original).Clone(); var badCandidate = (byte[])candidate.Clone();
        Invalid(() => Edit(Adopt, original, payloads, candidate));
        Check(source.SequenceEqual(Raw(original)) && badCandidate.SequenceEqual(candidate), "Rejected adoption modified its inputs.");
    }

    private static void Invalid(Action action)
        => Check(Catch(action) is InvalidDataException, "Noncanonical private candidate did not retain fatal preservation rejection.");
    private static IDisposable Open(byte[] bytes)
        => (IDisposable)Invoke(Create, null, bytes, new OriginalDependencyPackageLimits())!;
    private static byte[] Raw(object original) => (byte[])Prepared.GetField("Raw", All)!.GetValue(original)!;
    private static int DataOffset(object original) => (int)Prepared.GetField("DataOffset", All)!.GetValue(original)!;
    private static Dictionary<long, byte[]> Payloads() => new() { [1] = Bytes(7, 1, 2, 3, 4, 5, 6, 7) };
    private static byte[] Bytes(int count, params byte[] values) => BitConverter.GetBytes(count).Concat(values).ToArray();
    private static byte[] Edit(MethodInfo method, object original, Dictionary<long, byte[]> payloads, byte[]? candidate = null)
    {
        object?[] arguments = ["member", new Dictionary<int, bool>(), payloads, 4096,
            new List<OriginalStorageEditRecord>(), new List<OriginalGapPreservationRecord>()];
        if (method == Adopt) arguments = arguments.Concat([candidate]).ToArray();
        return (byte[])Invoke(method, original, arguments)!;
    }

    // Genuine format-22 metadata with a variable byte-array object, a retained
    // inter-object gap and tail. The changed array requires new alignment bytes.
    private static byte[] Fixture()
    {
        using var metadata = new MemoryStream(); using var writer = new BinaryWriter(metadata, Encoding.UTF8, true);
        void CString(string value) { writer.Write(Encoding.UTF8.GetBytes(value)); writer.Write((byte)0); }
        CString("2021.3.16f1"); writer.Write(19); writer.Write(true); writer.Write(1);
        writer.Write(1); writer.Write(false); writer.Write((short)-1); writer.Write(new byte[16]);
        var strings = new MemoryStream(); var offsets = new Dictionary<string, uint>();
        uint Offset(string value)
        {
            if (offsets.TryGetValue(value, out uint offset)) return offset;
            offset = (uint)strings.Length; offsets.Add(value, offset);
            strings.Write(Encoding.UTF8.GetBytes(value)); strings.WriteByte(0); return offset;
        }
        var nodes = new[] { ("GameObject", "Base", 0, 0, -1), ("vector", "m_Data", 1, 0, -1),
            ("Array", "Array", 2, 1, -1), ("int", "size", 3, 0, 4), ("UInt8", "data", 3, 0, 1) };
        foreach (var node in nodes) { Offset(node.Item1); Offset(node.Item2); }
        writer.Write(nodes.Length); writer.Write((int)strings.Length);
        for (int i = 0; i < nodes.Length; i++)
        {
            var node = nodes[i]; writer.Write((ushort)1); writer.Write((byte)node.Item3); writer.Write((byte)node.Item4);
            writer.Write(Offset(node.Item1)); writer.Write(Offset(node.Item2)); writer.Write(node.Item5); writer.Write(i); writer.Write(0); writer.Write(0L);
        }
        writer.Write(strings.ToArray()); writer.Write(0); writer.Write(2);
        for (int i = 0; i < 2; i++)
        {
            while ((48 + metadata.Position) % 4 != 0) writer.Write((byte)0);
            writer.Write((long)i + 1); writer.Write((long)i * 16); writer.Write(8u); writer.Write(0);
        }
        writer.Write(0); writer.Write(0); writer.Write(0); CString(""); writer.Flush();
        int dataOffset = (48 + (int)metadata.Length + 15) & ~15;
        byte[] result = new byte[dataOffset + 27];
        void Big(int offset, long value, int width)
        { for (int i = 0; i < width; i++) result[offset + width - i - 1] = (byte)((ulong)value >> (8 * i)); }
        Big(8, 22, 4); Big(20, metadata.Length, 4); Big(24, result.Length, 8); Big(32, dataOffset, 8);
        metadata.ToArray().CopyTo(result, 48);
        Bytes(4, 9, 8, 7, 6).CopyTo(result, dataOffset);
        for (int i = 8; i < 16; i++) result[dataOffset + i] = (byte)(0xa0 + i);
        Bytes(4, 5, 4, 3, 2).CopyTo(result, dataOffset + 16);
        result[^3] = 0xd1; result[^2] = 0xd2; result[^1] = 0xd3;
        return result;
    }
}
