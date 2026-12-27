using System.Reflection;
using AssetsTools.NET;
using ShaderConversion;
using ShaderConversion.Core;
using static OperandFixtureBuilder;
using static TestSupport;

internal static class MetadataCohortRegressions
{
    private static readonly Type Profile = typeof(BundleConverter).Assembly.GetType("ShaderConversion.OriginalInstanceSourceProfile", true)!;
    private static readonly MethodInfo ReadMetadata = Profile.GetMethod("ReadMetadataCore", All)!;
    private static readonly Type Inline = typeof(BundleConverter).Assembly.GetType("ShaderConversion.OriginalSourceInlineSamplers", true)!;
    private static readonly MethodInfo ReadSamplers = Inline.GetMethod("Read", All)!;

    internal static void Run(Action<string, Action> run)
    {
        run("Unlisted original instance members retain exact native metadata without material defaults", () =>
        {
            var record = ArrayRecord(); var bytes = record.WriteToByteArray(false); var program = ArrayProgram();
            var result = Read(record, program); var arrays = (List<OriginalInstanceSourceArray>)Profile.GetField("Arrays", All)!.GetValue(result)!;
            var source = arrays.Single();
            Check(source.SourceBufferName == "UnityInstancing_Props" && source.StructureName == "PropsArray"
                && source.Layout.Metadata!.ElementStrideBytes == 16 && source.Layout.Metadata.ByteSize == 32
                && source.Layout.Metadata.DeclaredMasks.SequenceEqual(new[] { 7, 7 }) && source.Layout.UsesStaticIndices,
                "Exact original group, count, stride or Float3 occupancy changed.");
            Check(Profile.GetField("Plan", All)!.GetValue(result) == null && record.WriteToByteArray(false).SequenceEqual(bytes),
                "Unbound metadata fabricated an instance plan or changed source bytes.");
        });
        run("A declared incompatible material property cannot become an unbound native member", () =>
            Rejected(() => Read(ArrayRecord(), ArrayProgram(), new() { ["_ExternalTint"] = Node("property", Number("m_Type", 2)) }), "UnsupportedShaderException"));
        run("A declared compatible material vector keeps its original metadata path", () =>
            Read(ArrayRecord(), ArrayProgram(), new() { ["_ExternalTint"] = Node("property", Number("m_Type", 1)) }));
        run("Unbound native instance members retain malformed range validation", () =>
        {
            var record = ArrayRecord(); record["m_ConstantBuffers"].Children[0]["m_StructParams"].Children[0]["m_VectorMembers"].Children[0]["m_Index"].AsInt = 8;
            Rejected(() => Read(record, ArrayProgram()), "ShaderValidationException");
        });
        run("Unbound native instance members cannot read their padding", () =>
            Rejected(() => Read(ArrayRecord(), ArrayProgram(15)), "UnsupportedShaderException"));
        run("Unbound native instance members remain Float32 only", () =>
        {
            var record = ArrayRecord(); record["m_ConstantBuffers"].Children[0]["m_StructParams"].Children[0]["m_VectorMembers"].Children[0]["m_Type"].AsInt = 1;
            Rejected(() => Read(record, ArrayProgram()), "UnsupportedShaderException");
        });
        run("Dedicated native object arrays cannot borrow unbound authored member ownership", () =>
            Rejected(() => Read(ArrayRecord(), ArrayProgram(), names: ["UnityInstancing_PerDraw0", "unity_Builtins0Array", "_ExternalTint"]), "UnsupportedShaderException"));
        run("Original rendering-layer arrays retain exact native matrices stride and scalar occupancy", () =>
        {
            var result = Read(NativeLayerRecord(), ArrayProgram(1, 18, 8), names: NativeNames());
            var source = ((List<OriginalInstanceSourceArray>)Profile.GetField("Arrays", All)!.GetValue(result)!).Single();
            Check(source.Layout.Metadata!.ElementStrideBytes == 144 && source.Layout.Metadata.ByteSize == 288
                && source.Layout.Metadata.DeclaredMasks[8] == 1 && source.Layout.ReadableMasks[8] == 1,
                "Original rendering-layer declaration, full native extent or observed lane changed.");
        });
        run("Original rendering-layer arrays cannot replace a declared material property", () =>
            Rejected(() => Read(NativeLayerRecord(), ArrayProgram(1, 18, 8), new() { ["unity_RenderingLayerArray"] = Node("property", Number("m_Type", 2)) }, NativeNames()), "UnsupportedShaderException"));
        run("Unknown native object-array tails cannot borrow rendering-layer ownership", () =>
            Rejected(() => Read(NativeLayerRecord(), ArrayProgram(1, 18, 8), names: ["UnityInstancing_PerDraw0", "unity_Builtins0Array", "unity_UnknownArray", "unity_ObjectToWorldArray", "unity_WorldToObjectArray"]), "UnsupportedShaderException"));
        run("Identity-only metadata has an explicit empty profile without a synthetic matrix", () =>
        {
            var result = ReadIdentity(); var plan = (OriginalInstanceStagePlan)Profile.GetField("Plan", All)!.GetValue(result)!;
            Check(plan.UsesIdentityOnlyVertex && plan.Arrays.Count == 0 && plan.BaseBufferRegister == null && !plan.TransfersInstanceId
                && ((List<OriginalInstanceSourceArray>)Profile.GetField("Arrays", All)!.GetValue(result)!).Count == 0,
                "Identity-only source metadata fabricated an object matrix, array or base.");
        });
        run("Identity-only metadata cannot consume an unproved MONO identity", () =>
            Rejected(() => ReadIdentity(true), "UnsupportedShaderException"));
        run("Static original vertex arrays retain typed native groups without a fabricated base", () =>
        {
            var result = ReadStaticVertex(); var plan = (OriginalInstanceStagePlan)Profile.GetField("Plan", All)!.GetValue(result)!;
            var source = ((List<OriginalInstanceSourceArray>)Profile.GetField("Arrays", All)!.GetValue(result)!).Single();
            Check(plan.UsesStaticInstanceArrays && plan.BaseBufferRegister == null && !plan.TransfersInstanceId
                && source.Layout.UsesStaticIndices && source.Layout.DeclaredRows == 7 && source.Layout.Metadata!.ByteSize == 288,
                "Static original metadata invented a base, dynamic index or different declaration/group extent.");
        });
        run("Static original vertex metadata cannot qualify a dynamic array declaration", () =>
            Rejected(() => ReadStaticVertex(true), "UnsupportedShaderException"));
        run("Original inline sampler descriptors retain every signed bit and occurrence order", () =>
        {
            var record = SamplerRecord((85, 1), (long.MinValue, 15)); var bytes = record.WriteToByteArray(false); var samplers = Samplers(record);
            Check(samplers.Select(s => s.Register).SequenceEqual(new[] { 1, 15 })
                && samplers.Select(s => s.Descriptor).SequenceEqual(new[] { 85L, long.MinValue })
                && record.WriteToByteArray(false).SequenceEqual(bytes), "Opaque inline sampler settings were interpreted or rewritten.");
            Check(Catch(() => ((IList<OriginalSpsSourceSampler>)samplers).Clear()) is NotSupportedException, "Sampler list remained mutable.");
        });
        run("Original inline sampler slot bounds remain fatal", () =>
        {
            Rejected(() => Samplers(SamplerRecord((85, -1))), "ShaderValidationException");
            Rejected(() => Samplers(SamplerRecord((85, 16))), "ShaderValidationException");
        });
        run("Original inline sampler duplicate slots remain fatal", () =>
            Rejected(() => Samplers(SamplerRecord((85, 1), (1, 1))), "ShaderValidationException"));
        run("Original bank sampler reports copy their input and retain no native admission", () =>
        {
            var samplers = Samplers(SamplerRecord((85, 1))).ToList();
            var bank = Bank(samplers); var paired = Paired(samplers); samplers.Clear();
            Check(bank.Samplers.Single().Descriptor == 85 && paired.Samplers.Single().Descriptor == 85
                && !bank.RuntimeAdmissionAllowed && !paired.RuntimeAdmissionAllowed,
                "Original sampler obligations were lost or admitted.");
            Check(Catch(() => ((IList<OriginalSpsSourceSampler>)bank.Samplers).Clear()) is NotSupportedException
                && Catch(() => ((IList<OriginalSpsSourceSampler>)paired.Samplers).Clear()) is NotSupportedException,
                "Public sampler obligations remained mutable.");
        });
        run("Unused original bank sampler reports preserve empty serialization", () =>
            Check(!Bank(null).ShouldSerializeSamplers() && !Paired(null).ShouldSerializeSamplers(), "Empty sampler contracts changed existing JSON output."));
        run("Original sampler preservation proves both retained and appended occurrences", () =>
            VerifySamplers(SamplerTree(false), SamplerTree(true), SamplerReport(Samplers(SamplerRecord((85, 1))))));
        run("Original sampler preservation rejects omitted descriptor obligations", () =>
            Rejected(() => VerifySamplers(SamplerTree(false), SamplerTree(true), SamplerReport([])), "ShaderValidationException"));
        run("Original sampler preservation rejects a changed appended descriptor", () =>
            Rejected(() => VerifySamplers(SamplerTree(false), SamplerTree(true, 42), SamplerReport(Samplers(SamplerRecord((85, 1))))), "ShaderValidationException"));
        run("Original sampler preservation rejects a changed retained descriptor", () =>
            Rejected(() => VerifySamplers(SamplerTree(false), SamplerTree(true, 85, 42), SamplerReport(Samplers(SamplerRecord((85, 1))))), "ShaderValidationException"));
    }

    private static object Read(AssetTypeValueField record, byte[] program, Dictionary<string, AssetTypeValueField>? properties = null, string[]? names = null)
    {
        names ??= ["UnityInstancing_Props", "PropsArray", "_ExternalTint"];
        Func<long, string> name = index => names[(int)index];
        return Invoke(ReadMetadata, null, record, 0, false, name, properties ?? new(), program, true)!;
    }

    private static object ReadIdentity(bool read = false)
    {
        var record = Node("record", List("m_GlobalKeywordIndices", Number("data", 0)), Number("m_GpuProgramType", 15), List("m_ConstantBuffers"));
        var instructions = new List<uint[]> { OutputDeclaration(15), Instruction(54, OutputDestination(15, 0), ImmediateVector(0, 0, 0, 0)) };
        if (read) instructions.Add(Instruction(54, OutputDestination(1, 0), RegisterOperand(1, 2, 2, 0, 0)));
        instructions.Add(Instruction(62));
        var program = BuildProgram(1, [new SignatureEntry("SV_InstanceID", 0, 8, 1, 0, 1, 0)], [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, 0)], instructions);
        return Invoke(Profile.GetMethod("Read", All)!, null, record, 1, false, (Func<long, string>)(_ => "INSTANCING_ON"),
            new Dictionary<string, AssetTypeValueField>(), program)!;
    }

    private static object ReadStaticVertex(bool dynamic = false)
    {
        var record = NativeLayerRecord(); record.Children.AddRange([List("m_GlobalKeywordIndices", Number("data", 5)), Number("m_GpuProgramType", 15)]);
        var names = NativeNames().Concat(new[] { "INSTANCING_ON" }).ToArray();
        var program = BuildProgram(1, [new SignatureEntry("SV_InstanceID", 0, 8, 1, 0, 1, 0)],
            [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, 0)],
            [InstructionWithSuffix(89u | (dynamic ? 0x800u : 0u), [], RegisterOperand(8, 2, 0, 15, 0, 7)), OutputDeclaration(15),
             Instruction(54, OutputDestination(15, 0), RegisterOperand(8, 2, 1, 0xe4, 0, 0)), Instruction(62)]);
        return Invoke(Profile.GetMethod("ReadMetadataOrMeasured", All)!, null, record, 1, false, (Func<long, string>)(i => names[(int)i]),
            new Dictionary<string, AssetTypeValueField>(), program)!;
    }

    private static void Rejected(Action operation, string type) => Check(Catch(operation).GetType().Name == type, "Metadata rejection classification changed.");
    private static IReadOnlyList<OriginalSpsSourceSampler> Samplers(AssetTypeValueField record)
        => (IReadOnlyList<OriginalSpsSourceSampler>)Invoke(ReadSamplers, null, record)!;

    private static OriginalMonoInstanceBankData Bank(IEnumerable<OriginalSpsSourceSampler>? samplers)
    {
        var constructor = typeof(OriginalMonoInstanceBankData).GetConstructors(All).Single();
        object?[] arguments = [0, 0, null, Array.Empty<OriginalSpsSourceBuffer>(), Array.Empty<OriginalInstanceSourceArray>(),
            Array.Empty<OriginalSpsSourceTexture>(), Array.Empty<int>(), null, null, samplers];
        return (OriginalMonoInstanceBankData)Invoke(constructor, null,
            arguments.Concat(constructor.GetParameters().Skip(arguments.Length).Select(p => p.DefaultValue)).ToArray())!;
    }

    private static OriginalStaticStereoSourceData Paired(IEnumerable<OriginalSpsSourceSampler>? samplers)
        => (OriginalStaticStereoSourceData)Invoke(typeof(OriginalStaticStereoSourceData).GetConstructors(All).Single(), null,
            0, 1, 0, false, Array.Empty<int>(), Array.Empty<int>(), Array.Empty<OriginalSpsSourceBuffer>(),
            Array.Empty<OriginalSpsSourceTexture>(), Array.Empty<ShaderConversion.Core.MonoOriginalBufferBank>(), Array.Empty<string>(), samplers)!;

    private static void VerifySamplers(AssetTypeValueField before, AssetTypeValueField after, ShaderConversionReport report)
        => Invoke(Inline.GetMethod("Verify", All)!, null, before, after, report);

    private static ShaderConversionReport SamplerReport(IReadOnlyList<OriginalSpsSourceSampler> samplers)
    {
        var requirement = (ShaderRuntimeRequirement)Invoke(typeof(ShaderRuntimeRequirement).GetConstructors(All).Single(), null,
            "UnadmittedOriginalStaticStereoSource", "OriginalProgram0", "Unfulfilled native sampler source.", 0, 0, null, null)!;
        typeof(ShaderRuntimeRequirement).GetProperty("OriginalStaticStereoSource")!.SetValue(requirement, Paired(samplers));
        return (ShaderConversionReport)Invoke(typeof(ShaderConversionReport).GetConstructors(All).Single(), null,
            "fixture", 1, 2, Array.Empty<ConversionReport>(), Array.Empty<StageConversionReport>(), Array.Empty<RuntimeBufferPlan>(),
            new[] { requirement }, null, null)!;
    }

    private static AssetTypeValueField SamplerTree(bool appended, long addedDescriptor = 85, long retainedDescriptor = 85)
    {
        AssetTypeValueField Record(int index, long descriptor) => Node("data", Number("m_BlobIndex", index), Number("m_GpuProgramType", 17),
            SamplerRecord((descriptor, 1))["m_Samplers"]);
        var records = appended ? new[] { Record(0, retainedDescriptor), Record(1, addedDescriptor) } : new[] { Record(0, retainedDescriptor) };
        return Node("Shader", Node("m_ParsedForm", List("m_SubShaders", Node("data", List("m_Passes", Node("data",
            Node("progFragment", List("m_SubPrograms", records))))))));
    }

    private static byte[] ArrayProgram(int mask = 7, uint rows = 2, uint row = 0) => BuildProgram(0, [], [new SignatureEntry("SV_Target", 0, 0, 3, 0, 15, 0)],
        [Instruction(89, RegisterOperand(8, 2, 0, 15, 0, rows)), OutputDeclaration(15),
         Instruction(54, OutputDestination(15, 0), ImmediateVector(0, 0, 0, 0)),
         Instruction(54, OutputDestination(mask, 0), RegisterOperand(8, 2, 1, 0xe4, 0, row)), Instruction(62)]);

    private static string[] NativeNames() => ["UnityInstancing_PerDraw0", "unity_Builtins0Array", "unity_RenderingLayerArray", "unity_ObjectToWorldArray", "unity_WorldToObjectArray"];

    private static AssetTypeValueField NativeLayerRecord()
    {
        var record = ArrayRecord(); var group = record["m_ConstantBuffers"].Children[0]; group["m_Size"].AsInt = 288;
        var structure = group["m_StructParams"].Children[0]; structure["m_StructSize"].AsInt = 144;
        var vector = structure["m_VectorMembers"].Children[0]; vector["m_Index"].AsInt = 128; vector["m_Dim"].AsInt = 1;
        AssetTypeValueField Matrix(int index, int offset) => Node("data", Number("m_NameIndex", index), Number("m_Index", offset), Number("m_ArraySize", 0), Number("m_Type", 0), Number("m_RowCount", 4));
        structure["m_MatrixMembers"].Children.AddRange([Matrix(3, 0), Matrix(4, 64)]);
        return record;
    }

    private static AssetTypeValueField ArrayRecord()
    {
        var member = Node("data", Number("m_NameIndex", 2), Number("m_Index", 0), Number("m_ArraySize", 0), Number("m_Type", 0), Number("m_Dim", 3));
        var structure = Node("data", Number("m_NameIndex", 1), Number("m_Index", 0), Number("m_ArraySize", 2), Number("m_StructSize", 16),
            List("m_VectorMembers", member), List("m_MatrixMembers"));
        var group = Node("data", Number("m_NameIndex", 0), Number("m_Size", 32), List("m_VectorParams"), List("m_MatrixParams"), List("m_StructParams", structure));
        return Node("record", List("m_ConstantBuffers", group), List("m_ConstantBufferBindings", Node("data", Number("m_NameIndex", 0), Number("m_Index", 0))), List("m_TextureParams"));
    }

    private static AssetTypeValueField SamplerRecord(params (long Descriptor, int Slot)[] samplers)
        => Node("record", List("m_Samplers", samplers.Select(s => Node("data", Number("sampler", s.Descriptor, true), Number("bindPoint", s.Slot))).ToArray()));

    private static AssetTypeValueField Number(string name, long value, bool wide = false) => new()
    {
        TemplateField = new() { Name = name, Type = wide ? "SInt64" : "int", ValueType = wide ? AssetValueType.Int64 : AssetValueType.Int32 },
        Value = wide ? new AssetTypeValue(value) : new AssetTypeValue(checked((int)value)), Children = []
    };
    private static AssetTypeValueField Node(string name, params AssetTypeValueField[] children) => new()
    {
        TemplateField = new() { Name = name, Type = name, ValueType = AssetValueType.None, Children = children.Select(c => c.TemplateField).ToList() },
        Children = children.ToList()
    };
    private static AssetTypeValueField List(string name, params AssetTypeValueField[] entries) => new()
    {
        TemplateField = new() { Name = name, Type = "Array", IsArray = true, ValueType = AssetValueType.Array },
        Value = new(AssetValueType.Array, new AssetTypeArrayInfo(entries.Length)), Children = entries.ToList()
    };
}
