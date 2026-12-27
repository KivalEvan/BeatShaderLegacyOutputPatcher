using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class OriginalSpiSourcePreservation
    {
        private sealed class Entry : OriginalSpiSelector
        {
            internal AssetTypeValueField Record;
            internal OriginalSpiSourceLayout Layout;
            internal bool Stereo => Global.Contains("STEREO_INSTANCING_ON");
        }

        internal static void Verify(AssetTypeValueField before, AssetTypeValueField after, ShaderConversionReport report, string version)
        {
            var requirements = report.RuntimeRequirements.Where(r => r.OriginalSpiSource != null).ToArray();
            RequirePreserved(report.RuntimeRequirements.Count(r => r.Kind == "UnadmittedOriginalSpiNativeFreeVaryingPair")
                == requirements.Count(r => r.OriginalSpiSource.NativeFreeVaryingPair != null),
                "Native-free varying source/delivery obligations lack their exact typed occurrences");
            var repairBindings = report.RuntimeRequirements.Where(r => r.Kind == OriginalSpiLayerParityRepairData.Kind).ToArray();
            var repairSources = requirements.Where(r => r.OriginalSpiSource.LayerParityRepair != null).ToArray();
            RequirePreserved(repairBindings.Length == repairSources.Length && repairBindings.Zip(repairSources, (binding, source) =>
                binding.SubShaderIndex == source.SubShaderIndex && binding.PassIndex == source.PassIndex
                && binding.BindingName == "OriginalProgram" + source.OriginalSpiSource.OriginalProgramIndex).All(same => same),
                "Literal layer repair obligations are missing or differ from their typed source occurrences");
            var boundsBindings = report.RuntimeRequirements.Where(r => r.Kind == OriginalSpiTwoElementArrayBoundsRepairData.Kind).ToArray();
            var boundsSources = requirements.Where(r => r.OriginalSpiSource.ArrayBoundsRepair != null).ToArray();
            RequirePreserved(boundsBindings.Length == boundsSources.Length && boundsBindings.Zip(boundsSources, (binding, source) =>
                binding.SubShaderIndex == source.SubShaderIndex && binding.PassIndex == source.PassIndex
                && binding.BindingName == "OriginalProgram" + source.OriginalSpiSource.OriginalProgramIndex).All(same => same),
                "Camera-array bounds obligations differ from their exact typed source occurrences");
            if (requirements.Length == 0) return;
            OriginalSpiSourceRule.VerifyOriginalRecords(before, after);
            var schema = ShaderSerializationSchema.Read(before);
            var originalStorage = ShaderProgramLayout.Read(before, schema.EntrySize, version);
            var convertedStorage = ShaderProgramLayout.Read(after, schema.EntrySize, version, converted: true);
            var original = originalStorage.TargetPrograms;
            var converted = convertedStorage.TargetPrograms;
            RequirePreserved(report.OriginalProgramCount == original.Count && report.OutputProgramCount == converted.Count
                && converted.Count == original.Count + requirements.Length && report.StageConversions.Count == requirements.Length
                && original.Zip(converted, (a, b) => a.SequenceEqual(b)).All(same => same),
                "Original flat SPI source prefix or occurrence counts changed");
            var constants = report.RuntimeRequirements.Where(r => r.Kind == "UnadmittedOriginalSpiConstantCarrier").ToArray();
            var constantSources = requirements.Where(r => r.OriginalSpiSource.ConstantCarrier != null).ToArray();
            RequirePreserved(constants.Length == constantSources.Length && constants.Zip(constantSources, (binding, source) =>
                binding.SubShaderIndex == source.SubShaderIndex && binding.PassIndex == source.PassIndex
                && binding.BindingName == "OriginalProgram" + source.OriginalSpiSource.OriginalProgramIndex).All(same => same),
                "Constant carrier source obligations are missing or differ from their occurrences");
            var clipBindings = report.RuntimeRequirements.Where(r => r.Kind == "UnadmittedOriginalSpiUniformClippedExit").ToArray();
            var clipSources = requirements.Where(r => r.OriginalSpiSource.UniformClippedExit != null).ToArray();
            RequirePreserved(clipBindings.Length == clipSources.Length && clipBindings.Zip(clipSources, (binding, source) =>
                binding.SubShaderIndex == source.SubShaderIndex && binding.PassIndex == source.PassIndex
                && binding.BindingName == "OriginalProgram" + source.OriginalSpiSource.OriginalProgramIndex).All(same => same),
                "Uniform clipped exit obligations are missing or differ from their source occurrences");
            var views = report.RuntimeRequirements.Where(r => r.Kind == "OriginalConstantBufferViews").ToArray();
            var viewSources = requirements.Where(r => r.OriginalSpiSource.OriginalBufferViewReads.Count != 0
                || r.OriginalSpiSource.PairedMonoBufferViews.Count != 0).ToArray();
            RequirePreserved(views.Length == viewSources.Length && views.Zip(viewSources, (view, source) =>
                view.BindingName == "OriginalProgram" + source.OriginalSpiSource.OriginalProgramIndex
                && view.SubShaderIndex == source.SubShaderIndex && view.PassIndex == source.PassIndex).All(same => same),
                "Original flat SPI view requirements differ from their source occurrences");
            var passes = Items(Field(before, "m_ParsedForm"), "m_SubShaders").Select(s => Items(s, "m_Passes")).ToArray();
            foreach (var passSources in requirements.GroupBy(r => Tuple.Create(r.SubShaderIndex, r.PassIndex)))
            {
                RequirePreserved(passSources.Key.Item1.HasValue && passSources.Key.Item2.HasValue,
                    "Original flat SPI source has no exact pass occurrence");
                int sub = passSources.Key.Item1.Value, pass = passSources.Key.Item2.Value;
                RequirePreserved(sub >= 0 && sub < passes.Length && pass >= 0 && pass < passes[sub].Count,
                    "Original flat SPI source pass occurrence is invalid");
                var finalPass = Items(Items(Field(after, "m_ParsedForm"), "m_SubShaders")[sub], "m_Passes")[pass];
                if (passSources.Any(r => r.OriginalSpiSource.LayerParityRepair != null || r.OriginalSpiSource.ArrayBoundsRepair != null))
                {
                    var oldPass = passes[sub][pass];
                    var names = Items(oldPass, "m_NameIndices").ToDictionary(n => Number(n, "second"), n => Text(n, "first"));
                    string keyField = schema.EntrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
                    var marker = Items(finalPass, "m_NameIndices").Single(n => Text(n, "first") == "ASSET_PIPELINE_COMPATIBILITY");
                    int expectedCount = 0;
                    foreach (var stage in new[] { Tuple.Create("progVertex", 1), Tuple.Create("progFragment", 0) })
                    {
                        var oldSpi = originalStorage.TargetRecords(oldPass, stage.Item1)
                            .Where(r => Items(r, keyField).Select(Number).Select(n => names[n]).Contains("STEREO_INSTANCING_ON")).ToArray();
                        expectedCount += oldSpi.Length;
                        foreach (var occurrence in oldSpi.GroupBy(r => Hash(r.WriteToByteArray(false))))
                        {
                            var sourceRecord = occurrence.First();
                            int count = passSources.Count(r => r.OriginalSpiSource.Plan.Stage == stage.Item2
                                && r.OriginalSpiSource.OriginalProgramIndex == Number(sourceRecord, "m_BlobIndex")
                                && Items(Field(finalPass, stage.Item1), "m_SubPrograms").Any(record =>
                                    Number(record, "m_BlobIndex") == original.Count + System.Array.IndexOf(requirements, r)
                                    && AppendedRecord(sourceRecord, schema.EntrySize, Number(marker, "second"), original.Count + System.Array.IndexOf(requirements, r),
                                        r.OriginalSpiSource.StaticFirstEye != null && stage.Item2 == 1).WriteToByteArray(false).SequenceEqual(record.WriteToByteArray(false))));
                            RequirePreserved(count == occurrence.Count(), "Literal layer repair omits or duplicates an original SPI selector occurrence");
                        }
                    }
                    RequirePreserved(expectedCount == passSources.Count(), "Literal layer repair lacks the complete original SPI selector cohort");
                }
                foreach (var stage in new[] { Tuple.Create("progVertex", 1), Tuple.Create("progFragment", 0),
                    Tuple.Create("progGeometry", 2), Tuple.Create("progHull", 3), Tuple.Create("progDomain", 4), Tuple.Create("progRayTracing", 5) })
                {
                    if (passes[sub][pass][stage.Item1].IsDummy) continue;
                    RequirePreserved(Items(Field(finalPass, stage.Item1), "m_SubPrograms").Count
                        == Items(Field(passes[sub][pass], stage.Item1), "m_SubPrograms").Count
                            + passSources.Count(r => r.OriginalSpiSource.Plan.Stage == stage.Item2),
                        "Original flat SPI appended stage occurrences differ from the complete reported source cohort");
                }
            }
            var properties = new Lazy<Dictionary<string, AssetTypeValueField>>(() => ShaderMaterialProperties.ReadOriginal(
                Items(Field(Field(before, "m_ParsedForm"), "m_PropInfo"), "m_Props"), version));
            var entries = new Dictionary<Tuple<int, int>, List<Entry>>();
            var fragmentProofs = new Dictionary<Tuple<int, int>, Dictionary<Entry, StageConversionResult>>();
            List<Entry> ReadPass(int sub, int pass)
            {
                var key = Tuple.Create(sub, pass);
                if (entries.TryGetValue(key, out var existing)) return existing;
                RequirePreserved(sub >= 0 && sub < passes.Length && pass >= 0 && pass < passes[sub].Count,
                    "Original flat SPI source pass association is invalid");
                var owner = passes[sub][pass]; var names = Items(owner, "m_NameIndices").ToDictionary(v => Number(v, "second"), v => Text(v, "first"));
                string Name(long index) { RequirePreserved(names.TryGetValue(index, out var value), "Original flat SPI source name disappeared"); return value; }
                var result = new List<Entry>();
                foreach (var stage in new[] { Tuple.Create("progVertex", 1), Tuple.Create("progFragment", 0) })
                foreach (var record in Items(Field(owner, stage.Item1), "m_SubPrograms"))
                {
                    var global = Items(record, schema.EntrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(Number).Select(Name).ToArray();
                    if (Number(record, "m_GpuProgramType") < 15 || Number(record, "m_GpuProgramType") > 18) continue;
                    int index = checked((int)Number(record, "m_BlobIndex"));
                    RequirePreserved(index >= 0 && index < original.Count, "Original flat SPI source index disappeared");
                    var program = UnityProgram.Parse(original[index]); bool stereo = global.Contains("STEREO_INSTANCING_ON");
                    OriginalSpiSourceLayout layout;
                    if (global.Contains("UNITY_SINGLE_PASS_STEREO")) layout = null;
                    else if (LegacyUnlitRule.HasProceduralInstancingVariant(owner))
                        layout = OriginalProceduralSourceProfile.ReadSpi(record, Name, stage.Item2, stereo, properties.Value, program.Dxbc);
                    else if (global.Contains("INSTANCING_ON"))
                        layout = OriginalSpiSourceLayout.ReadInstanced(record, Name, stage.Item2, stereo, properties.Value, program.Dxbc);
                    else layout = OriginalSpiSourceLayout.Read(record, Name, stage.Item2, stereo);
                    result.Add(new Entry { Index = index, Stage = stage.Item2, Tier = checked((int)Number(record, "m_ShaderHardwareTier")),
                        Record = record, Program = program, Layout = layout, Global = global,
                        Local = schema.EntrySize == 8 ? new string[0] : Items(record, "m_LocalKeywordIndices").Select(Number).Select(Name).ToArray() });
                }
                OriginalSpiSelector.PrepareKeys(result);
                entries.Add(key, result); return result;
            }
            for (int i = 0; i < requirements.Length; i++)
            {
                var requirement = requirements[i]; var data = requirement.OriginalSpiSource;
                RequirePreserved(data.UniformClippedExit == null || data.ConstantCarrier == null
                    && data.StaticFirstEye == null && data.CameraPosition == null,
                    "Uniform clipped exit cannot combine unrelated routing proofs");
                RequirePreserved(requirement.SubShaderIndex.HasValue && requirement.PassIndex.HasValue,
                    "Original flat SPI source occurrence has no pass association");
                if (data.NativeFreeVaryingPair != null)
                {
                    RequirePreserved(requirement.Kind == "UnadmittedOriginalSpiNativeFreeVaryingPair"
                        && requirement.BindingName == "OriginalProgram" + data.OriginalProgramIndex,
                        "Native-free varying delivery obligation differs from its exact source occurrence");
                    int sub = requirement.SubShaderIndex.Value, pass = requirement.PassIndex.Value;
                    RequirePreserved(sub >= 0 && sub < passes.Length && pass >= 0 && pass < passes[sub].Count,
                        "Native-free varying pass association is invalid");
                    var appended = Items(Items(Field(after, "m_ParsedForm"), "m_SubShaders")[sub], "m_Passes")[pass];
                    OriginalSpiNativeFreeVaryingPairProfile.Verify(passes[sub][pass], appended, originalStorage,
                        original.Select(UnityProgram.Parse).ToArray(), converted, schema.EntrySize, original.Count + i, data, report.StageConversions[i]);
                    continue;
                }
                RequirePreserved(requirement.Kind != "UnadmittedOriginalSpiNativeFreeVaryingPair",
                    "Native-free varying obligation is missing its typed source/delivery descriptor");
                var cohort = ReadPass(requirement.SubShaderIndex.Value, requirement.PassIndex.Value);
                var appendedPass = Items(Items(Field(after, "m_ParsedForm"), "m_SubShaders")[requirement.SubShaderIndex.Value], "m_Passes")[requirement.PassIndex.Value];
                var marker = Items(appendedPass, "m_NameIndices").Where(n => Text(n, "first") == "ASSET_PIPELINE_COMPATIBILITY").ToArray();
                RequirePreserved(marker.Length == 1, "Original flat SPI marked record has no unique compatibility selector");
                var appendedRecords = Items(Field(appendedPass, data.Plan.Stage == 1 ? "progVertex" : "progFragment"), "m_SubPrograms")
                    .Where(r => Number(r, "m_BlobIndex") == original.Count + i).ToArray();
                RequirePreserved(appendedRecords.Length == 1, "Original flat SPI appended record occurrence is ambiguous");
                var sources = cohort.Where(v => v.Index == data.OriginalProgramIndex && v.Stereo && v.Stage == data.Plan.Stage
                    && AppendedRecord(v.Record, schema.EntrySize, Number(marker[0], "second"), original.Count + i,
                        data.StaticFirstEye != null && v.Stage == 1).WriteToByteArray(false).SequenceEqual(appendedRecords[0].WriteToByteArray(false))).ToArray();
                RequirePreserved(sources.Length > 0 && !data.RuntimeAdmissionAllowed && data.RequiresAllOriginalBufferBits
                    && data.RequiresOriginalNativeDispatch, "Original flat SPI source identity or native obligations changed");
                var source = sources[0];
                var pairedIndices = cohort.Where(v => !v.Stereo && v.FamilyKey == source.FamilyKey).Select(v => v.Index).Distinct().OrderBy(v => v).ToArray();
                RequirePreserved(pairedIndices.Length > 0 && pairedIndices.SequenceEqual(data.PairedMonoProgramIndices),
                    "Original flat SPI paired MONO selector cohort changed");
                RequirePreserved(Partners(source, cohort).Select(v => v.Index).Distinct().OrderBy(v => v)
                    .SequenceEqual(data.LinkedOriginalProgramIndices), "Original flat SPI linked selector cohort changed");
                var expectedLayout = data.Plan.Buffers.Any(b => b.PreserveOriginalView) ? source.Layout.WithOriginalViews(true) : source.Layout;
                RequirePreserved(SamePlan(expectedLayout.Plan, data.Plan), "Original flat SPI source layout/view eligibility changed");
                var passKey = Tuple.Create(requirement.SubShaderIndex.Value, requirement.PassIndex.Value);
                if (!fragmentProofs.TryGetValue(passKey, out var peerProofs))
                    fragmentProofs.Add(passKey, peerProofs = new Dictionary<Entry, StageConversionResult>());
                OriginalSpiSourceData PeerData(Entry peer)
                {
                    // Blob indices can be shared across tiers or native metadata records. Match
                    // the actual marked record occurrence, not only its executable index.
                    foreach (var occurrence in requirements.Select((value, index) => new { Value = value, Index = index }))
                    {
                        var value = occurrence.Value; var candidate = value.OriginalSpiSource;
                        if (value.SubShaderIndex != requirement.SubShaderIndex || value.PassIndex != requirement.PassIndex
                            || candidate.Plan.Stage != peer.Stage || candidate.OriginalProgramIndex != peer.Index) continue;
                        var record = AppendedRecord(peer.Record, schema.EntrySize, Number(marker[0], "second"),
                            original.Count + occurrence.Index, candidate.StaticFirstEye != null && peer.Stage == 1);
                        if (!Items(Field(appendedPass, peer.Stage == 1 ? "progVertex" : "progFragment"), "m_SubPrograms")
                            .Any(r => Number(r, "m_BlobIndex") == original.Count + occurrence.Index
                                && r.WriteToByteArray(false).SequenceEqual(record.WriteToByteArray(false)))) continue;
                        var layout = candidate.Plan.Buffers.Any(b => b.PreserveOriginalView) ? peer.Layout.WithOriginalViews(true) : peer.Layout;
                        RequirePreserved(SamePlan(layout.Plan, candidate.Plan), "Original flat SPI peer native layout differs from its exact source occurrence");
                        return candidate;
                    }
                    throw new ShaderValidationException("Original flat SPI peer has no matching marked source occurrence", ShaderValidationFailure.Preservation);
                }
                var constantProofs = new Dictionary<Entry, StageConversionResult>();
                StageConversionResult FinalPixel(Entry peer)
                {
                    if (constantProofs.TryGetValue(peer, out var constant)) return constant;
                    if (peerProofs.TryGetValue(peer, out var cached)) return cached;
                    var peerData = peer.Stereo ? PeerData(peer) : null;
                    StageConversionResult result;
                    if (peerData?.ArrayBoundsRepair != null)
                        result = ReplayArrayBounds(peer, peerData, cohort, passes[requirement.SubShaderIndex.Value][requirement.PassIndex.Value], out _);
                    else if (peerData?.CameraPosition != null) result = ReplayCamera(peer, peerData, cohort);
                    else if (peerData?.StaticFirstEye != null)
                        result = D3D11OriginalStaticFirstEyeSource.Convert(
                            cohort.First(v => v.Index == peerData.StaticFirstEye.MonoProgramIndex && !v.Stereo).Program.Dxbc,
                            peer.Program.Dxbc, peerData.StaticFirstEye.Plan);
                    else
                    {
                        result = D3D11Original2021Source.Preserve(peer.Program.Dxbc, peer.Layout.Plan);
                        if (!result.Success) result = D3D11Original2021Source.Preserve(peer.Program.Dxbc, peer.Layout.WithOriginalViews(true).Plan);
                        if (!result.Success && peer.Stage == 0 && peer.Stereo)
                        {
                            var vertices = Partners(peer, cohort);
                            result = D3D11Original2021Source.PreserveWithOriginalStereoBufferViews(peer.Program.Dxbc,
                                peer.Layout.WithOriginalViews(true).Plan, vertices.Select(v => v.Program.Dxbc).ToArray(),
                                vertices.Select(v => v.Layout.Plan).ToArray());
                        }
                    }
                    peerProofs.Add(peer, result); return result;
                }
                if (data.ConstantCarrier != null)
                {
                    constantProofs = ReplayConstant(source, data.ConstantCarrier, cohort, FinalPixel);
                    if (source.Global.Contains("INSTANCING_ON"))
                    {
                        var native = report.RuntimeRequirements.Where(r => r.SubShaderIndex == requirement.SubShaderIndex
                            && r.PassIndex == requirement.PassIndex && r.OriginalInstanceSource?.Source.OriginalProgramIndex == source.Index
                            && r.OriginalInstanceSource.Source.Stage == source.Stage).Select(r => r.OriginalInstanceSource).ToArray();
                        RequirePreserved(native.Length > 0 && native.Any(value => ConstantInstanceMatches(source, data.ConstantCarrier.Value, value)),
                            "Constant carrier instance descriptor differs from the original arrays or falsely claims an instance transfer");
                    }
                }
                StageConversionResult proof;
                if (data.ArrayBoundsRepair != null)
                {
                    proof = ReplayArrayBounds(source, data, cohort,
                        passes[requirement.SubShaderIndex.Value][requirement.PassIndex.Value], out var expectedBounds);
                    RequirePreserved(proof.Success && expectedBounds.Same(data.ArrayBoundsRepair),
                        "Camera-array bounds source, typed fields, instructions or complete companion cohort differs");
                    proof.Report.AssociatePrograms(source.Index, source.Program.Dxbc, proof.Program);
                    RequirePreserved(report.StageConversions[i].ChangedOriginalInstructionOffsets != null
                        && report.StageConversions[i].OriginalInputs != null && SameRepairReport(proof.Report, report.StageConversions[i]),
                        "Camera-array bounds stage report cannot independently reproduce");
                }
                else if (data.LayerParityRepair != null)
                {
                    RequirePreserved(source.Stage == 1 && source.Stereo && data.StaticFirstEye == null && data.CameraPosition == null
                        && data.ConstantCarrier == null && data.UniformClippedExit == null && data.NativeFreeVaryingPair == null,
                        "Literal layer repair cannot combine unrelated source or routing corrections");
                    var peers = Partners(source, cohort); var finals = peers.Select(FinalPixel).ToArray();
                    RequirePreserved(finals.All(p => p.Success) && finals.Zip(peers, (p, entry) => p.Program.SequenceEqual(entry.Program.Dxbc)).All(same => same),
                        "Literal layer repair requires the complete unchanged original fragment cohort");
                    var plans = peers.Select((entry, n) => Reads(finals[n]).Count > 0 ? entry.Layout.WithOriginalViews(true).Plan : entry.Layout.Plan).ToArray();
                    proof = D3D11OriginalSpiLayerParityRepair.Convert(source.Program.Dxbc, expectedLayout.Plan,
                        peers.Select(p => p.Program.Dxbc).ToArray(), plans, out var witness);
                    RequirePreserved(proof.Success, "Literal layer repair cannot independently reproduce: " + string.Join("; ", proof.Diagnostics));
                    var expectedRepair = new OriginalSpiLayerParityRepairData(witness,
                        Hash(passes[requirement.SubShaderIndex.Value][requirement.PassIndex.Value].WriteToByteArray(false)),
                        Hash(source.Record.WriteToByteArray(false)), Hash(source.Program.Encode()), Hash(source.Program.Dxbc), Hash(proof.Program),
                        peers.Select(p => new OriginalSpiLayerParityConsumer(p.Index, Hash(p.Record.WriteToByteArray(false)), Hash(p.Program.Encode()), Hash(p.Program.Dxbc))));
                    RequirePreserved(expectedRepair.Same(data.LayerParityRepair), "Literal layer repair source, instruction, header or complete consumer identities differ");
                    proof.Report.AssociatePrograms(source.Index, source.Program.Dxbc, proof.Program);
                    RequirePreserved(SameRepairReport(proof.Report, report.StageConversions[i]), "Literal layer repair stage report cannot independently reproduce");
                }
                else if (data.ConstantCarrier != null) proof = constantProofs[source];
                else if (data.UniformClippedExit != null)
                {
                    RequirePreserved(source.Stage == 1 && source.Stereo && data.StaticFirstEye == null && data.CameraPosition == null,
                        "Uniform clipped exit cannot borrow another source correction");
                    var originalPass = passes[requirement.SubShaderIndex.Value][requirement.PassIndex.Value];
                    foreach (var stage in schema.EntrySize == 8 ? new[] { "progGeometry", "progHull", "progDomain" }
                        : new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                        RequirePreserved(!originalStorage.TargetRecords(originalPass, stage).Any()
                            && !convertedStorage.TargetRecords(appendedPass, stage).Any(),
                            "Uniform clipped exit has an intervening source or final stage");
                    proof = ReplayUniformClip(source, expectedLayout, data.UniformClippedExit, cohort, FinalPixel);
                }
                else if (data.StaticFirstEye != null)
                {
                    RequirePreserved(data.OriginalBufferViewReads.Count == 0 && data.PairedMonoBufferViews.Count == 0
                        && !data.Plan.Buffers.Any(b => b.PreserveOriginalView)
                        && !data.StaticFirstEye.Plan.Mono.Buffers.Concat(data.StaticFirstEye.Plan.Stereo.Buffers).Any(b => b.PreserveOriginalView),
                        "Static first-eye source cannot borrow ordinary view preservation");
                    proof = D3D11OriginalStaticFirstEyeSource.Convert(UnityProgram.Parse(original[data.StaticFirstEye.MonoProgramIndex]).Dxbc,
                        source.Program.Dxbc, data.StaticFirstEye.Plan);
                }
                else if (data.CameraPosition != null) proof = ReplayCamera(source, data, cohort);
                else proof = Prove(source, expectedLayout, cohort, FinalPixel, constantProofs);
                RequirePreserved(proof.Success && Reads(proof).SequenceEqual(data.OriginalBufferViewReads),
                    "Original flat SPI unchanged buffer-view occurrence proof cannot reproduce for program " + source.Index
                    + ": " + string.Join("; ", proof.Diagnostics));
                if (data.StaticFirstEye == null && data.CameraPosition == null)
                    VerifyPeerViews(source, expectedLayout, cohort, requirement, requirements, FinalPixel);
                if (data.CameraPosition != null)
                {
                    foreach (var vertex in Partners(source, cohort))
                    {
                        var vertexData = PeerData(vertex);
                        var vertexLayout = vertexData.Plan.Buffers.Any(b => b.PreserveOriginalView)
                            ? vertex.Layout.WithOriginalViews(true) : vertex.Layout;
                        RequirePreserved(SamePlan(vertexLayout.Plan, vertexData.Plan), "Camera companion source layout changed");
                        var standalone = D3D11Original2021Source.Preserve(vertex.Program.Dxbc, vertexLayout.Plan);
                        var linked = Prove(vertex, vertexLayout, cohort, FinalPixel, constantProofs);
                        RequirePreserved(linked.Success, "Independent camera complete vertex cohort cannot reproduce: " + string.Join("; ", linked.Diagnostics));
                        if (standalone.Success)
                        {
                            var link = D3D11Original2021Source.ValidateLink(linked.Program, vertexLayout.Plan, proof.Program, expectedLayout.Plan);
                            RequirePreserved(link.Success, "Independent camera fragment link cannot reproduce: " + string.Join("; ", link.Diagnostics));
                        }
                        VerifyPeerViews(vertex, vertexLayout, cohort, requirement, requirements, FinalPixel);
                    }
                }
                var stageReport = report.StageConversions[i];
                RequirePreserved(stageReport.OriginalProgramIndex == source.Index
                    && (stageReport.OriginalBufferViewReads ?? System.Array.Empty<OriginalConstantBufferViewRead>()).SequenceEqual(data.OriginalBufferViewReads),
                    "Original flat SPI stage/view reports differ from their source occurrence");
                var paired = new List<OriginalSpiPairedMonoBufferViews>();
                foreach (int index in data.PairedMonoProgramIndices)
                {
                    var mono = cohort.FirstOrDefault(v => v.Index == index && !v.Stereo && v.FamilyKey == source.FamilyKey);
                    RequirePreserved(mono != null, "Original flat SPI paired MONO occurrence disappeared");
                    var monoLayout = mono.Layout;
                    var viewLayout = monoLayout.WithOriginalViews(true);
                    StageConversionResult monoProof;
                    if (!viewLayout.Plan.Buffers.Any(b => b.PreserveOriginalView)) monoProof = Prove(mono, monoLayout, cohort, FinalPixel, constantProofs);
                    else
                    {
                        monoProof = Prove(mono, viewLayout, cohort, FinalPixel, constantProofs);
                        if (!monoProof.Success) monoProof = Prove(mono, monoLayout, cohort, FinalPixel, constantProofs);
                        else if (Reads(monoProof).Count != 0) monoLayout = viewLayout;
                    }
                    RequirePreserved(monoProof.Success, "Original flat SPI paired MONO source proof cannot reproduce");
                    VerifyPeerViews(mono, monoLayout, cohort, requirement, requirements, FinalPixel);
                    if (Reads(monoProof).Count != 0) paired.Add(new OriginalSpiPairedMonoBufferViews(index, Reads(monoProof)));
                }
                paired = paired.OrderBy(v => v.OriginalProgramIndex).ToList();
                RequirePreserved(paired.Count == data.PairedMonoBufferViews.Count && paired.Zip(data.PairedMonoBufferViews, (a, b) =>
                    a.OriginalProgramIndex == b.OriginalProgramIndex && a.Reads.SequenceEqual(b.Reads)).All(same => same),
                    "Original flat SPI paired MONO view occurrences changed");
                var expected = source.Program.Clone(); expected.Dxbc = proof.Program;
                expected.Keywords = expected.Keywords.Concat(new[] { "ASSET_PIPELINE_COMPATIBILITY" }).ToArray();
                RequirePreserved(converted[original.Count + i].SequenceEqual(expected.Encode()),
                    "Original flat SPI appended envelope differs from its reproduced exact source proof");
            }
        }

        private static StageConversionResult ReplayArrayBounds(Entry source, OriginalSpiSourceData data,
            List<Entry> cohort, AssetTypeValueField pass, out OriginalSpiTwoElementArrayBoundsRepairData expected)
        {
            expected = null;
            RequirePreserved(source.Stage == 0 && source.Stereo && data.StaticFirstEye == null && data.CameraPosition == null
                && data.LayerParityRepair == null && data.ConstantCarrier == null && data.UniformClippedExit == null
                && data.NativeFreeVaryingPair == null && data.OriginalBufferViewReads.Count == 0 && data.PairedMonoBufferViews.Count == 0
                && cohort.All(entry => !entry.Global.Concat(entry.Local).Any(key => key == "INSTANCING_ON"
                    || key == "PROCEDURAL_INSTANCING_ON" || key == "DOTS_INSTANCING_ON")),
                "Camera-array bounds repair cannot combine another source, object or routing correction");
            var mono = cohort.Where(entry => !entry.Stereo && entry.Stage == 0 && entry.FamilyKey == source.FamilyKey).ToArray();
            RequirePreserved(mono.Length > 0 && mono.All(entry => data.PairedMonoProgramIndices.Contains(entry.Index)),
                "Camera-array bounds repair lost a complete original MONO field counterpart");
            var peers = Partners(source, cohort);
            RequirePreserved(peers.Length > 0 && peers.All(peer => D3D11Original2021Source.Preserve(peer.Program.Dxbc, peer.Layout.Plan).Success),
                "Camera-array bounds repair requires the complete unchanged strict vertex cohort");
            var proof = OriginalSpiTwoElementArrayBoundsProfile.Convert(source.Program.Dxbc, mono[0].Layout, source.Layout,
                peers.Select(peer => peer.Program.Dxbc).ToArray(), peers.Select(peer => peer.Layout.Plan).ToArray(), out var witness);
            if (!proof.Success) return proof;
            expected = new OriginalSpiTwoElementArrayBoundsRepairData(witness, Hash(pass.WriteToByteArray(false)),
                Hash(source.Record.WriteToByteArray(false)), Hash(source.Program.Encode()),
                peers.Select(peer => new OriginalSpiArrayBoundsCompanion(peer.Index, Hash(peer.Record.WriteToByteArray(false)),
                    Hash(peer.Program.Encode()), Hash(peer.Program.Dxbc))));
            return proof;
        }

        private static bool SameRepairReport(StageConversionReport a, StageConversionReport b) => a.VersionToken == b.VersionToken && a.Stage == b.Stage
            && a.StereoInstancing == b.StereoInstancing && a.OriginalProgramIndex == b.OriginalProgramIndex && a.OriginalProgramSha256 == b.OriginalProgramSha256
            && a.OutputProgramSha256 == b.OutputProgramSha256 && a.OriginalInstructionCount == b.OriginalInstructionCount
            && a.UnchangedOriginalInstructionCount == b.UnchangedOriginalInstructionCount && a.InsertedInstructionCount == b.InsertedInstructionCount
            && a.ChangedOriginalInstructionOffsets.SequenceEqual(b.ChangedOriginalInstructionOffsets) && a.EyeInputRegister == b.EyeInputRegister
            && a.EyeOutputRegister == b.EyeOutputRegister && a.EyeReadCount == b.EyeReadCount && a.IdentityScaleOffsetReadCount == b.IdentityScaleOffsetReadCount
            && a.StereoTextureSampleCount == b.StereoTextureSampleCount && a.UsesFragmentDiscard == b.UsesFragmentDiscard && a.WritesFragmentDepth == b.WritesFragmentDepth
            && a.RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer == b.RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer
            && a.OriginalInputs.Count == b.OriginalInputs.Count && a.OriginalInputs.Zip(b.OriginalInputs, (x, y) => x.Semantic == y.Semantic
                && x.SemanticIndex == y.SemanticIndex && x.SystemValue == y.SystemValue && x.ComponentType == y.ComponentType && x.Register == y.Register
                && x.SignatureMask == y.SignatureMask && x.UsedMask == y.UsedMask && x.DeclaredMask == y.DeclaredMask && x.ConsumedMask == y.ConsumedMask).All(same => same);

        private static bool ConstantInstanceMatches(Entry source, uint literal, OriginalInstanceSourceData data)
        {
            var expected = source.Layout.InstanceStage;
            var actual = data.InstanceStage;
            bool Member(RuntimeBufferParameter a, RuntimeBufferParameter b) => a.Semantic == b.Semantic && a.ByteOffset == b.ByteOffset
                && a.ComponentCount == b.ComponentCount && a.MatrixRows == b.MatrixRows && a.ArrayCount == b.ArrayCount && a.NumericType == b.NumericType;
            bool Array(OriginalInstanceSourceArray a, OriginalInstanceSourceArray b) => a.SourceBufferName == b.SourceBufferName
                && a.StructureName == b.StructureName && a.Register == b.Register && a.Layout.Profile == b.Layout.Profile
                && a.Layout.ElementStrideBytes == b.Layout.ElementStrideBytes && a.Layout.DeclaredRows == b.Layout.DeclaredRows
                && a.Layout.ByteSize == b.Layout.ByteSize && a.Layout.UsesStaticIndices == b.Layout.UsesStaticIndices
                && a.Layout.ReadableMasks.SequenceEqual(b.Layout.ReadableMasks) && a.Members.Count == b.Members.Count
                && a.Members.Zip(b.Members, Member).All(same => same);
            return expected == null ? actual == null : actual != null && actual.ConstantCarrierValue == literal && !actual.TransfersInstanceId
                && actual.Stage == expected.Stage && actual.Mode == expected.Mode && actual.BaseBufferRegister == expected.BaseBufferRegister
                && actual.RequiresGenuineVertexInstanceId == expected.RequiresGenuineVertexInstanceId
                && data.Arrays.Count == source.Layout.InstanceArrays.Count
                && data.Arrays.Zip(source.Layout.InstanceArrays, Array).All(same => same);
        }

        private static Dictionary<Entry, StageConversionResult> ReplayConstant(Entry source, OriginalSpiConstantCarrierData data,
            List<Entry> entries, Func<Entry, StageConversionResult> finalPixel)
        {
            RequirePreserved(data.Stage == source.Stage && !data.TransfersInstanceId && !data.RuntimeAdmissionAllowed,
                "Constant carrier source stage or admission facts changed");
            var opposite = Partners(source, entries);
            var selected = new[] { source }.Concat(opposite).Concat(opposite.SelectMany(peer => Partners(peer, entries))).Distinct().ToArray();
            var mono = selected.SelectMany(peer => entries.Where(v => !v.Stereo && v.FamilyKey == peer.FamilyKey)).Distinct().ToArray();
            RequirePreserved(selected.All(v => v.Stereo) && mono.Length > 0, "Constant carrier source lacks its paired MONO cohort");
            RequirePreserved(data.FragmentArrayIndex == (selected.Any(v => v.Stage == 0 && v.Layout.Plan.BaseBuffer.HasValue) ? "B" : null),
                "Constant carrier fragment index expression changed");
            var all = selected.Concat(mono).ToArray();
            var proofs = new Dictionary<Entry, StageConversionResult>();
            foreach (bool stereo in new[] { true, false })
            {
                var vertices = all.Where(v => v.Stereo == stereo && v.Stage == 1).ToArray();
                var pixels = all.Where(v => v.Stereo == stereo && v.Stage == 0).ToArray();
                var finals = pixels.Select(finalPixel).ToArray();
                RequirePreserved(finals.All(p => p.Success), "Constant carrier final consumer cannot independently reproduce");
                var result = D3D11Original2021Source.PreserveConstantCarrierCohort(vertices.Select(v => v.Program.Dxbc).ToArray(),
                    vertices.Select(v => v.Layout.Plan).ToArray(), finals.Select(p => p.Program).ToArray(), pixels.Select(v => v.Layout.Plan).ToArray());
                RequirePreserved(result.Success && result.Value == data.Value,
                    "Constant carrier complete source proof cannot reproduce: " + string.Join("; ", result.Diagnostics));
                for (int i = 0; i < vertices.Length; i++) proofs.Add(vertices[i], result.Vertices[i]);
                for (int i = 0; i < pixels.Length; i++) proofs.Add(pixels[i], result.Fragments[i]);
            }
            var expected = all.Select(v => new OriginalConstantCarrierProgram(v.Index, v.Stage, v.Stereo,
                Hash(v.Record.WriteToByteArray(false)), Hash(v.Program.Dxbc), Hash(proofs[v].Program)))
                .OrderBy(v => v.OriginalProgramIndex).ThenBy(v => v.RecordSha256, StringComparer.Ordinal).ToArray();
            RequirePreserved(expected.Length == data.Programs.Count && expected.Zip(data.Programs, (a, b) =>
                a.OriginalProgramIndex == b.OriginalProgramIndex && a.Stage == b.Stage && a.Stereo == b.Stereo
                && a.RecordSha256 == b.RecordSha256 && a.OriginalDxbcSha256 == b.OriginalDxbcSha256
                && a.FinalDxbcSha256 == b.FinalDxbcSha256).All(same => same),
                "Constant carrier program, record, selector or complete cohort identities differ");
            return proofs;
        }

        private static string Hash(byte[] bytes)
        {
            using (var hash = System.Security.Cryptography.SHA256.Create())
                return string.Concat(hash.ComputeHash(bytes).Select(value => value.ToString("x2")));
        }

        private static StageConversionResult ReplayUniformClip(Entry source, OriginalSpiSourceLayout layout,
            OriginalSpiUniformClippedExitData data, List<Entry> entries, Func<Entry, StageConversionResult> finalPixel)
        {
            var peers = Partners(source, entries); var finals = peers.Select(finalPixel).ToArray();
            RequirePreserved(finals.All(p => p.Success), "Uniform clipped exit final consumer cannot independently reproduce");
            var plans = peers.Select((p, i) => Reads(finals[i]).Count > 0 ? p.Layout.WithOriginalViews(true).Plan : p.Layout.Plan).ToArray();
            var proof = D3D11Original2021Source.PreserveWithUniformClippedExit(source.Program.Dxbc, layout.Plan,
                finals.Select(p => p.Program).ToArray(), plans, out var witness);
            RequirePreserved(proof.Success, "Uniform clipped exit compound source proof cannot reproduce: " + string.Join("; ", proof.Diagnostics));
            var expected = new OriginalSpiUniformClippedExitData(witness, layout, Hash(source.Record.WriteToByteArray(false)),
                Hash(source.Program.Dxbc), Hash(proof.Program), peers.Select((peer, i) => new OriginalSpiUniformClipConsumer(peer.Index,
                    Hash(peer.Record.WriteToByteArray(false)), Hash(peer.Program.Dxbc), Hash(finals[i].Program))));
            RequirePreserved(expected.Same(data), "Uniform clipped exit source words, native fields or complete final consumer identities differ");
            return proof;
        }

        private static StageConversionResult ReplayCamera(Entry source, OriginalSpiSourceData data, List<Entry> cohort)
        {
            var camera = data.CameraPosition;
            StageConversionResult proof;
            RequirePreserved((camera.Plan != null) != (camera.OriginalResourcePlan != null),
                "Camera correction must retain exactly one explicit original-layout contract");
            var monoPlan = camera.Plan?.Mono ?? camera.OriginalResourcePlan.Mono;
            var stereoPlan = camera.Plan?.Stereo ?? camera.OriginalResourcePlan.Stereo;
            RequirePreserved(data.OriginalBufferViewReads.Count == 0 && data.PairedMonoBufferViews.Count == 0
                && !data.Plan.Buffers.Any(b => b.PreserveOriginalView)
                && !monoPlan.Buffers.Concat(stereoPlan.Buffers).Any(b => b.PreserveOriginalView),
                "Camera correction cannot borrow ordinary view preservation");
            var peers = cohort.Where(v => data.LinkedOriginalProgramIndices.Contains(v.Index) && v.Stage == 1 && v.Stereo).ToArray();
            if (camera.OriginalResourcePlan == null)
                proof = D3D11OriginalSpiCameraPositionSource.Convert(cohort.First(v => v.Index == camera.MonoProgramIndex && !v.Stereo).Program.Dxbc,
                    source.Program.Dxbc, camera.Plan, peers.Select(v => v.Program.Dxbc).ToArray(), peers.Select(v => v.Layout.Plan).ToArray());
            else
            {
                var mono = cohort.FirstOrDefault(v => v.Index == camera.MonoProgramIndex && !v.Stereo && v.FamilyKey == source.FamilyKey);
                RequirePreserved(mono != null, "Independent camera correction lost its original MONO selector");
                var monoLayout = mono.Layout.WithOriginalViews(false); var stereoLayout = source.Layout.WithOriginalViews(false);
                var expectedCamera = OriginalSpiCameraPositionProfile.Read(monoLayout, stereoLayout);
                RequirePreserved(SamePlan(expectedCamera.Mono, monoPlan) && SamePlan(expectedCamera.Stereo, stereoPlan)
                    && expectedCamera.Fields.Count == camera.OriginalResourcePlan.Fields.Count
                    && expectedCamera.Fields.Zip(camera.OriginalResourcePlan.Fields, (a, b) => a.MonoRegister == b.MonoRegister
                        && a.MonoRow == b.MonoRow && a.StereoRegister == b.StereoRegister && a.StereoRow == b.StereoRow
                        && a.Rows == b.Rows && a.Mask == b.Mask && a.EyeStrideRows == b.EyeStrideRows).All(same => same),
                    "Independent camera correction changed its original typed field or resource layouts");
                proof = D3D11OriginalSpiCameraPositionSource.PrepareWithOriginalResources(mono.Program.Dxbc,
                    source.Program.Dxbc, camera.OriginalResourcePlan);
            }
            return proof;
        }

        private static IReadOnlyList<OriginalConstantBufferViewRead> Reads(StageConversionResult proof)
            => proof.Report?.OriginalBufferViewReads ?? System.Array.Empty<OriginalConstantBufferViewRead>();

        internal static AssetTypeValueField AppendedRecord(AssetTypeValueField original, int width, long marker, int index, bool staticVertex)
        {
            var record = original.Clone(); SetNumber(Field(record, "m_BlobIndex"), index);
            if (staticVertex && !record["m_ShaderRequirements"].IsDummy)
                SetNumber(Field(record, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements") | (1L << 21));
            var keys = Array(Field(record, width == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices"));
            ReplaceArray(keys, keys.Children.Concat(new[] { new AssetTypeValueField
            { TemplateField = keys.TemplateField.Children[1], Value = new AssetTypeValue(checked((ushort)marker)),
                Children = new List<AssetTypeValueField>() } }).ToList());
            return record;
        }

        private static StageConversionResult Prove(Entry source, OriginalSpiSourceLayout layout, List<Entry> cohort,
            Func<Entry, StageConversionResult> finalPixel, IReadOnlyDictionary<Entry, StageConversionResult> constantProofs)
        {
            if (constantProofs.TryGetValue(source, out var constant)) return constant;
            var proof = D3D11Original2021Source.Preserve(source.Program.Dxbc, layout.Plan);
            if (!proof.Success && source.Stage == 0 && source.Stereo)
            {
                var vertices = Partners(source, cohort);
                proof = D3D11Original2021Source.PreserveWithOriginalStereoBufferViews(source.Program.Dxbc, layout.Plan,
                    vertices.Select(v => v.Program.Dxbc).ToArray(), vertices.Select(v => v.Layout.Plan).ToArray());
            }
            if (proof.Success || source.Stage != 1 || !source.Stereo
                && !source.Global.Any(k => k == "INSTANCING_ON" || k == "PROCEDURAL_INSTANCING_ON")) return proof;
            var peers = Partners(source, cohort);
            var proofs = peers.Select(finalPixel).ToArray();
            if (proofs.Any(p => !p.Success)) return proofs.First(p => !p.Success);
            var plans = peers.Select((v, i) => Reads(proofs[i]).Count > 0 ? v.Layout.WithOriginalViews(true).Plan : v.Layout.Plan).ToArray();
            return source.Stereo
                ? D3D11Original2021Source.PreserveWithUnobservedCarrier(source.Program.Dxbc, layout.Plan, proofs.Select(p => p.Program).ToArray(), plans)
                : D3D11Original2021Source.PreserveWithUnobservedMonoCarrier(source.Program.Dxbc, layout.Plan, proofs.Select(p => p.Program).ToArray(), plans);
        }

        private static Entry[] Partners(Entry source, List<Entry> cohort)
        {
            return cohort.Where(v => !v.Global.Contains("UNITY_SINGLE_PASS_STEREO")
                && v.Stage != source.Stage && v.Stereo == source.Stereo && v.LinkKey == source.LinkKey).ToArray();
        }

        private static void VerifyPeerViews(Entry source, OriginalSpiSourceLayout layout, List<Entry> cohort,
            ShaderRuntimeRequirement owner, ShaderRuntimeRequirement[] requirements, Func<Entry, StageConversionResult> finalPixel)
        {
            if (source.Stage != 1 || D3D11Original2021Source.Preserve(source.Program.Dxbc, layout.Plan).Success) return;
            foreach (var peer in Partners(source, cohort))
            {
                var proof = finalPixel(peer);
                RequirePreserved(proof.Success, "Original flat SPI carrier companion view proof cannot reproduce");
                if (Reads(proof).Count == 0) continue;
                RequirePreserved(requirements.Where(r => r.SubShaderIndex == owner.SubShaderIndex && r.PassIndex == owner.PassIndex)
                    .Any(r => peer.Stereo
                        ? r.OriginalSpiSource.OriginalProgramIndex == peer.Index && r.OriginalSpiSource.OriginalBufferViewReads.SequenceEqual(Reads(proof))
                        : r.OriginalSpiSource.PairedMonoBufferViews.Any(v => v.OriginalProgramIndex == peer.Index && v.Reads.SequenceEqual(Reads(proof)))),
                    "Original flat SPI carrier companion view obligations are missing");
            }
        }

        private static bool SamePlan(Original2021StagePlan a, Original2021StagePlan b)
            => a.Stage == b.Stage && a.Stereo == b.Stereo && a.StereoBuffer == b.StereoBuffer && a.BaseBuffer == b.BaseBuffer
                && a.StructuredBufferRegister == b.StructuredBufferRegister && a.StructuredBufferByteStride == b.StructuredBufferByteStride
                && a.Samplers.SequenceEqual(b.Samplers) && a.Buffers.Count == b.Buffers.Count
                && a.Buffers.Zip(b.Buffers, (x, y) => x.Register == y.Register && x.Rows == y.Rows && x.ElementStrideRows == y.ElementStrideRows
                    && x.PreserveOriginalView == y.PreserveOriginalView && x.ReadableMasks.SequenceEqual(y.ReadableMasks)).All(same => same)
                && a.Textures.Count == b.Textures.Count && a.Textures.Zip(b.Textures, (x, y) =>
                    x.Register == y.Register && x.Dimension == y.Dimension && x.StereoArray == y.StereoArray).All(same => same)
                && a.StereoBanks.Count == b.StereoBanks.Count && a.StereoBanks.Zip(b.StereoBanks, (x, y) =>
                    x.SourceRow == y.SourceRow && x.TargetRow == y.TargetRow && x.RowCount == y.RowCount && x.IdentityScaleOffset == y.IdentityScaleOffset).All(same => same);
    }
}
