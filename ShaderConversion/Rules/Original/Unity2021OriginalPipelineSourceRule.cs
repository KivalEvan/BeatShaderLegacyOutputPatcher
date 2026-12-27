using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using ShaderConversion.Experimental.OriginalDependencies;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Keep player program/parameter records separate and qualify every complete original chain.
    internal static class Unity2021OriginalPipelineSourceRule
    {
        private const string Spi = "STEREO_INSTANCING_ON", Marker = "ASSET_PIPELINE_COMPATIBILITY";
        private static readonly Tuple<string, int>[] Stages = { Tuple.Create("progVertex", 1), Tuple.Create("progHull", 3),
            Tuple.Create("progDomain", 4), Tuple.Create("progGeometry", 2), Tuple.Create("progFragment", 0) };
        private sealed class Variant
        {
            internal Unity2021PlayerVariant Source;
            internal UnityProgram Program;
            internal Unity2021OriginalPipelineSourceLayout Layout;
            internal StageConversionReport Report;
            internal readonly List<Unity2021PipelineSourceCohort> Cohorts = new List<Unity2021PipelineSourceCohort>();
            internal readonly List<int> Mono = new List<int>();
        }
        internal static bool IsCandidate(AssetTypeValueField tree, string version)
        {
            if (!ShaderSerializationSchema.Read(tree).IsPlayer) return false;
            return Items(Field(tree, "m_ParsedForm"), "m_SubShaders").SelectMany(sub => Items(sub, "m_Passes"))
                .Any(pass => Stages.Where(stage => stage.Item2 >= 2).Any(stage => Items(Field(pass, stage.Item1), "m_PlayerSubPrograms")
                    .Any(bucket => Array(bucket).Children.Count != 0)));
        }
        internal static ShaderRewrite Patch(AssetTypeValueField tree, string version, bool addTags,
            OriginalRequiredShaderGraphCoordinator.Context context)
        {
            Require(context != null && !addTags, "Player original pipeline requires its exact offline graph owner and unchanged tags");
            context.Validate(tree, version);
            return ReproduceForPreservation(tree, version, context.IndependentOwner);
        }
        internal static ShaderRewrite ReproduceForPreservation(AssetTypeValueField tree, string version, bool independentOwner)
        {
            var schema = ShaderSerializationSchema.Read(tree);
            Require(schema.IsPlayer && (version == "2021.3.16f1" || schema.HasStageKeywordMasks), "Original pipeline requires supported player storage");
            var original = Unity2021ShaderSchema.Inspect(tree);
            Require(original.StageCounts.SequenceEqual(new long[] { 3 }) || original.StageCounts.SequenceEqual(new long[] { 5 }),
                "Player original pipeline requires its complete three- or five-stage platform layout");
            Require(!original.KeywordNames.Contains(Marker) && original.KeywordNames.Length < 256,
                "Original player pipeline compatibility keyword is already present or exceeds storage");
            int spi = System.Array.IndexOf(original.KeywordNames, Spi), marker = original.KeywordNames.Length;
            Require(spi >= 0 && original.KeywordFlags[spi] == 0, "Original player pipeline SPI selector must be global");
            var form = Field(tree, "m_ParsedForm"); var output = new List<byte[]>(original.Entries);
            var reports = new List<StageConversionReport>(); var requirements = new List<ShaderRuntimeRequirement>();
            var covered = new HashSet<Unity2021PlayerVariant>(); bool geometryOwner = false;
            var subshaders = Items(form, "m_SubShaders"); Require(subshaders.Count > 0, "Original player pipeline has no subshader");
            for (int si = 0; si < subshaders.Count; si++)
            {
                var passes = Items(subshaders[si], "m_Passes"); Require(passes.Count > 0, "Original player pipeline subshader has no passes");
                for (int pi = 0; pi < passes.Count; pi++)
                {
                    var pass = passes[pi];
                    if (Number(pass, "m_Type") == 1)
                    {
                        Unity2021OriginalSourceRule.RequireUsePass(pass);
                        requirements.Add(new ShaderRuntimeRequirement("Original2021UsePass", Text(pass, "m_UseName"),
                            "UNFULFILLED exact original programless UsePass identity, dependency resolution, pass selection, native state and ordered scheduling. The complete original entry remains unchanged.", si, pi)); continue;
                    }
                    if (Number(pass, "m_Type") == 2)
                    {
                        Unity2021OriginalSourceRule.RequireCapture(pass); string name = Text(pass, "m_TextureName");
                        requirements.Add(new ShaderRuntimeRequirement(name.Length == 0 ? "PerObjectGrabPass" : "NamedGrabPass", name.Length == 0 ? "_GrabTexture" : name,
                            "UNFULFILLED original ordered capture, native view/sampler, producer timing, source pixels and lifetime. The complete original capture entry is retained; no resource or native admission is supplied.", si, pi)); continue;
                    }
                    Require(Number(pass, "m_Type") == 0 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                        && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                        "Original player pipeline excludes unknown or procedural executable pass contracts");
                    var stageVariants = Stages.ToDictionary(stage => stage.Item2, stage => original.Variants
                        .Where(variant => ReferenceEquals(variant.CommonParameters, Field(Field(pass, stage.Item1), "m_CommonParameters"))).ToArray());
                    bool geometry = stageVariants[2].Length != 0; geometryOwner |= geometry;
                    bool tessellation = stageVariants[3].Length != 0 || stageVariants[4].Length != 0;
                    Require(!tessellation || geometry && stageVariants[3].Length != 0 && stageVariants[4].Length != 0,
                        "Original player tessellation requires a complete original five-stage chain");
                    int[] chain = tessellation ? new[] { 1, 3, 4, 2, 0 } : geometry ? new[] { 1, 2, 0 } : new[] { 1, 0 };
                    Require(chain.All(stage => stageVariants[stage].Length > 0) && Number(pass, "m_ProgramMask") == chain.Sum(stage => 1L << (stage + 1)),
                        "Original player pipeline stage records and program mask differ");
                    foreach (var stage in Stages.Where(stage => !chain.Contains(stage.Item2))) Unity2021OriginalSourceRule.RequireAbsent(Field(pass, stage.Item1));
                    Unity2021OriginalSourceRule.RequireAbsent(Field(pass, "progRayTracing"));
                    if (schema.HasPassCompilerPlatforms)
                    {
                        var platforms = Field(Field(pass, "m_Platforms"), "Array");
                        Require(platforms.Value.ValueType == AssetValueType.ByteArray && platforms.AsByteArray.SequenceEqual(new byte[] { 4 }),
                            "Original player pipeline compiler platform differs from D3D11");
                    }
                    var names = new Dictionary<long, string>();
                    foreach (var pair in Items(pass, "m_NameIndices"))
                    {
                        long index = Number(pair, "second"); string name = Text(pair, "first");
                        RequireValid(index >= 0 && name.Length > 0 && !names.ContainsKey(index) && !names.ContainsValue(name), "Invalid player pipeline name association"); names.Add(index, name);
                    }
                    var variants = new List<Variant>();
                    foreach (int stage in chain)
                    {
                        string stageName = Stages.Single(value => value.Item2 == stage).Item1;
                        Require(PlayerKeywordSelection.Read(pass, stageName, schema, original.KeywordNames.Length).Contains(spi),
                            "Player pipeline SPI keyword is absent from a participating selection mask");
                        foreach (var source in stageVariants[stage])
                        {
                            RequireValid(covered.Add(source), "Player original pipeline occurrence has ambiguous pass ownership");
                            Require(source.IsTierIndependent, "Player pipeline requires complete collapsed stage cohorts");
                            var program = original.Programs[source.ProgramIndex]; program.RequireMetadataModel();
                            Require(Model(program.ProgramType, stage) != 0 && program.Keywords.All(key => key != "UNITY_SINGLE_PASS_STEREO"
                                && key != "STEREO_MULTIVIEW_ON" && key != "STEREO_CUBEMAP_RENDER_ON"
                                && !key.Contains("INSTANCING") || key == Spi || key == "INSTANCING_ON"),
                                "Player pipeline source has an unqualified stage, model or stereo/instance selector");
                            bool stereo = program.Keywords.Contains(Spi), instanced = program.Keywords.Contains("INSTANCING_ON");
                            Require(!instanced || Field(pass, "m_HasInstancingVariant").AsBool, "Player pipeline instance selector lacks its original pass declaration");
                            var layout = Unity2021OriginalPipelineSourceLayout.Read(original.Parameters[source.ParameterIndex], source.CommonParameters, names, stage, stereo, program.Dxbc);
                            Require(!layout.Plan.BaseBuffer.HasValue && layout.Plan.Buffers.All(buffer => buffer.ElementStrideRows == 0) || instanced,
                                "Player pipeline native base/array lacks its exact instance selector");
                            variants.Add(new Variant { Source = source, Program = program, Layout = layout });
                        }
                    }
                    string Key(Variant variant) => variant.Source.StageName + ":" + variant.Source.Bucket + ":" + variant.Program.ProgramType + ":"
                        + string.Join("/", variant.Program.Keywords.Where(key => key != Spi).OrderBy(key => key, StringComparer.Ordinal));
                    foreach (int stage in chain)
                    {
                        var members = variants.Where(variant => variant.Layout.Plan.Stage == stage).ToArray();
                        var mono = members.Where(variant => !variant.Layout.Plan.Stereo).GroupBy(Key).ToArray();
                        var stereo = members.Where(variant => variant.Layout.Plan.Stereo).GroupBy(Key).ToArray();
                        Require(mono.Length > 0 && mono.Select(group => group.Key).OrderBy(key => key, StringComparer.Ordinal)
                            .SequenceEqual(stereo.Select(group => group.Key).OrderBy(key => key, StringComparer.Ordinal)),
                            "Player pipeline lacks complete original MONO/SPI stage, model, bucket and feature partners");
                        foreach (var group in mono.Concat(stereo))
                            Require(group.All(variant => variant.Source.ProgramIndex == group.First().Source.ProgramIndex
                                && variant.Source.ParameterIndex == group.First().Source.ParameterIndex
                                && variant.Source.Record.WriteToByteArray(false).SequenceEqual(group.First().Source.Record.WriteToByteArray(false))),
                                "Player pipeline has conflicting duplicate selector occurrences");
                        foreach (var variant in members.Where(variant => variant.Layout.Plan.Stereo))
                            variant.Mono.AddRange(mono.Single(group => group.Key == Key(variant)).Select(member => member.Source.ProgramIndex));
                    }
                    bool Compatible(Variant first, Variant second)
                    {
                        if (first.Source.Bucket != second.Source.Bucket || first.Layout.Plan.Stereo != second.Layout.Plan.Stereo
                            || Model(first.Program.ProgramType, first.Layout.Plan.Stage) != Model(second.Program.ProgramType, second.Layout.Plan.Stage)) return false;
                        var domain = new HashSet<string>(variants.Where(variant => variant.Layout.Plan.Stage == first.Layout.Plan.Stage).SelectMany(variant => variant.Program.Keywords), StringComparer.Ordinal);
                        domain.IntersectWith(variants.Where(variant => variant.Layout.Plan.Stage == second.Layout.Plan.Stage).SelectMany(variant => variant.Program.Keywords));
                        return first.Program.Keywords.Where(domain.Contains).OrderBy(key => key, StringComparer.Ordinal)
                            .SequenceEqual(second.Program.Keywords.Where(domain.Contains).OrderBy(key => key, StringComparer.Ordinal));
                    }
                    int tuples = 0;
                    void Visit(List<Variant> tuple)
                    {
                        if (tuple.Count < chain.Length)
                        {
                            foreach (var variant in variants.Where(variant => variant.Layout.Plan.Stage == chain[tuple.Count]
                                && tuple.All(partner => Compatible(partner, variant))))
                            { tuple.Add(variant); Visit(tuple); tuple.RemoveAt(tuple.Count - 1); }
                            return;
                        }
                        RequireLimit(++tuples <= 4096, "Player pipeline complete-cohort proof budget exceeded");
                        var proof = D3D11OriginalSpiPipelineSource.ValidateLink(tuple.Select(variant => variant.Program.Dxbc).ToArray(), tuple.Select(variant => variant.Layout.Plan).ToArray(), out var stageReports);
                        RequireProgram(proof.RejectionKind, "Original player pipeline [" + string.Join(",", tuple.Select(variant => variant.Source.ProgramIndex)) + "]: " + string.Join("; ", proof.Diagnostics));
                        var association = new Unity2021PipelineSourceCohort(tuple.Select(variant => variant.Source.ProgramIndex), tuple.Select(variant => variant.Source.ParameterIndex), tuple[0].Source.Bucket);
                        for (int index = 0; index < tuple.Count; index++) { tuple[index].Report = stageReports[index]; tuple[index].Cohorts.Add(association); }
                    }
                    Visit(new List<Variant>());
                    Require(variants.All(variant => variant.Report != null && variant.Cohorts.Count > 0), "Player pipeline occurrence lacks a fully proved original chain");
                    var additions = variants.Where(variant => variant.Layout.Plan.Stereo).ToArray();
                    RequireLimit(output.Count + additions.Length <= UnityProgramTable.MaximumOutputProgramCount, "Player pipeline output table exceeds its limit");
                    foreach (var variant in additions)
                    {
                        int appended = output.Count; var envelope = variant.Program.Clone(); envelope.Keywords = envelope.Keywords.Concat(new[] { Marker }).ToArray();
                        var record = variant.Source.Record.Clone(); SetNumber(Field(record, "m_BlobIndex"), appended); Append(Array(Field(record, "m_KeywordIndices")), marker);
                        var stage = Field(pass, variant.Source.StageName); var records = Array(Items(stage, "m_PlayerSubPrograms")[variant.Source.Bucket]);
                        ReplaceArray(records, records.Children.Concat(new[] { record }).ToList());
                        Append(Array(Items(stage, "m_ParameterBlobIndices")[variant.Source.Bucket]), variant.Source.ParameterIndex); output.Add(envelope.Encode());
                        variant.Report.AssociatePrograms(variant.Source.ProgramIndex, variant.Program.Dxbc, envelope.Dxbc); reports.Add(variant.Report);
                        requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalPlayerPipelineSource", "OriginalPlayerPipelineProgram" + variant.Source.ProgramIndex,
                            "UNFULFILLED complete original player native pipeline, common/variant composition, every original buffer bit including padding, resource view/dimension/sampler, source producer, timing and lifetime. Preserve original MONO/SPI selectors, pass state/order, source-entry draw units, native primitive IDs, topology, stream/GS emission, patch phases, native base B and physical P=2*V+E, complete pairs and widened B+V in 0..1 for two-element structures. All primitive/patch inputs must retain one physical instance/eye. Original targets, depth, exact source viewports, stage bindings, device capability and native scheduling remain unfulfilled. No native provider, source substitute, missing stage or execution permission is supplied.", si, pi)
                        { Unity2021PipelineSource = new Unity2021PipelineSourceData(version, variant.Source.ProgramIndex, variant.Source.ParameterIndex, variant.Source.Bucket, appended,
                            variant.Layout.Plan, variant.Layout.Buffers, variant.Layout.Textures, chain, variant.Mono.Distinct().OrderBy(index => index), variant.Cohorts) });
                    }
                    PlayerKeywordSelection.AppendMarker(pass, schema, marker, additions.Select(variant => variant.Source).ToArray());
                    requirements.Add(new ShaderRuntimeRequirement("Original2021PipelinePass", Text(Field(pass, "m_State"), "m_Name"),
                        "UNFULFILLED exact complete original pass role, all render/MRT/depth/stencil state, per-light/shadow/camera ordering, topology and source-native pipeline delivery. No pass reclassification, host target or scheduler is supplied.", si, pi));
                }
            }
            Require(geometryOwner && covered.Count == original.Variants.Count, "Player pipeline requires complete genuine geometry ownership and every original occurrence");
            requirements.Add(new ShaderRuntimeRequirement(independentOwner ? "UnadmittedOriginalShaderData" : "UnadmittedOriginalShaderGraph", "Unity2021PipelineOwner",
                "UNFULFILLED original owner, dependency roots, input producers, complete native pipeline registration and ordered dispatch. Offline source proof is not execution permission."));
            requirements.Add(new ShaderRuntimeRequirement("MaterialKeyword", Marker, "Consumer-owned SPI-only compatibility selection after every exact original pipeline obligation is fulfilled. Original records and parameter entries remain unchanged."));
            var namesArray = Array(Field(form, "m_KeywordNames")); var markerName = namesArray.Children[0].Clone(); markerName.AsString = Marker;
            ReplaceArray(namesArray, namesArray.Children.Concat(new[] { markerName }).ToList());
            var flagField = Field(form, "m_KeywordFlags"); var flags = flagField.TemplateField.IsArray ? flagField : Field(flagField, "Array");
            if (flags.Value.ValueType == AssetValueType.ByteArray) flags.AsByteArray = original.KeywordFlags.Concat(new byte[] { 1 }).ToArray(); else Append(Array(flagField), 1);
            var blob = UnityProgramTable.Encode(output, 12); Field(Field(tree, "compressedBlob"), "Array").AsByteArray = blob.Compressed;
            foreach (var value in new[] { Tuple.Create("offsets", 0L), Tuple.Create("compressedLengths", (long)blob.Compressed.Length), Tuple.Create("decompressedLengths", (long)blob.DecompressedLength) })
                SetSingleNumber(Array(Array(Field(tree, value.Item1)).Children[0]), value.Item2);
            return new ShaderRewrite { OriginalPrograms = original.Entries, OutputPrograms = output, Report = new ShaderConversionReport(Text(form, "m_Name"), original.Programs.Count,
                original.Programs.Count + reports.Count, new List<ConversionReport>().AsReadOnly(), reports.AsReadOnly(), runtimeRequirements: requirements.AsReadOnly()) };
        }
        private static int Model(uint type, int stage)
            => type == (stage == 1 ? 15 : stage == 0 ? 17 : stage == 2 ? 19 : -1) ? 4
                : type == (stage == 1 ? 16 : stage == 0 ? 18 : stage == 2 ? 20 : stage == 3 ? 21 : 22) ? 5 : 0;
        private static void Append(AssetTypeValueField array, long value)
        {
            RequireValid(array.Children.Count > 0, "Original player pipeline append requires its existing typed element");
            var item = array.Children[0].Clone(); SetNumber(item, value); ReplaceArray(array, array.Children.Concat(new[] { item }).ToList());
        }
    }
}
