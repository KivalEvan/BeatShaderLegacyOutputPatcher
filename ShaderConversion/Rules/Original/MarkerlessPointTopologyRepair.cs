using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Proof of an authored HS/GS topology contradiction. Draw and pass admission stay with the owner.
    internal static class MarkerlessPointTopologyRepair
    {
        private const uint GeometrySm4 = 19, GeometrySm5 = 20, HullSm5 = 21;
        private const int TessellationWithGeometry = (1 << 1) | (1 << 2) | (1 << 3) | (1 << 4) | (1 << 5);
        private const string Spi = "STEREO_INSTANCING_ON";

        private sealed class Selector
        {
            internal AssetTypeValueField Record;
            internal int Index;
            internal long Tier;
            internal long[] Global, Local;
            internal bool MonoOrSpi;
            internal UnityProgram Program;
        }

        internal static bool TryRepair(AssetTypeValueField source, string version, out AssetTypeValueField repaired,
            out int repairedPrograms)
        {
            if (source == null || version == null) throw new ArgumentNullException(source == null ? nameof(source) : nameof(version));
            repaired = null;
            repairedPrograms = 0;
            try
            {
                var schema = ShaderSerializationSchema.Read(source);
                var platforms = Items(source, "platforms");
                if (schema.IsPlayer || platforms.Count != 1 || Number(platforms[0]) != 4) return false;

                var result = source.Clone();
                var layout = ShaderProgramLayout.Read(result, schema.EntrySize, version);
                var original = layout.TargetPrograms;
                var programs = new UnityProgram[original.Count];
                var output = new List<byte[]>(original);
                var appended = new Dictionary<DxbcParsingScope.ByteKey, int>();
                var replacements = new Dictionary<int, (int Index, byte[] Executable)>();
                using var parsing = DxbcParsingScope.Begin();
                foreach (var sub in Items(Field(result, "m_ParsedForm"), "m_SubShaders"))
                foreach (var pass in Items(sub, "m_Passes"))
                {
                    if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != TessellationWithGeometry) continue;
                    var hullRecords = Items(Field(pass, "progHull"), "m_SubPrograms");
                    var geometryRecords = Items(Field(pass, "progGeometry"), "m_SubPrograms");
                    if (hullRecords.Count == 0 || geometryRecords.Count == 0
                        || Items(Field(pass, "progDomain"), "m_SubPrograms").Count == 0
                        || Items(Field(pass, "progVertex"), "m_SubPrograms").Count == 0
                        || Items(Field(pass, "progFragment"), "m_SubPrograms").Count == 0) continue;

                    var names = new Dictionary<string, long>(StringComparer.Ordinal);
                    var distinctIndices = new HashSet<long>();
                    var stereoNames = new HashSet<long>();
                    foreach (var pair in Items(pass, "m_NameIndices"))
                    {
                        long index = Number(pair, "second");
                        string name = Text(pair, "first");
                        RequireValid(index >= 0 && index <= int.MaxValue && distinctIndices.Add(index) && !names.ContainsKey(name),
                            "Invalid topology repair name indices");
                        names.Add(name, index);
                        if (IsStereo(name)) stereoNames.Add(index);
                    }

                    var hulls = ReadSelectors(hullRecords, HullSm5);
                    var geometries = ReadSelectors(geometryRecords, GeometrySm5).Where(g => g.Program.ProgramType == GeometrySm5).ToArray();
                    var global = new HashSet<long>(hulls.SelectMany(h => h.Global));
                    var local = new HashSet<long>(hulls.SelectMany(h => h.Local));
                    global.IntersectWith(geometries.SelectMany(g => g.Global));
                    local.IntersectWith(geometries.SelectMany(g => g.Local));
                    // Ordinary keywords used by only one stage do not constrain the other stage.
                    // Stereo stays explicit even when a mode is missing from one stage's bank.
                    global.UnionWith(stereoNames);
                    local.UnionWith(stereoNames);
                    string Compatible(Selector row) => ShaderHardwareTierPairing.Family(row.Tier,
                        row.Global.Where(global.Contains), row.Local.Where(local.Contains));

                    var consumers = geometries.ToLookup(Compatible, StringComparer.Ordinal);
                    foreach (var cohort in hulls.Where(h => h.MonoOrSpi).GroupBy(Compatible, StringComparer.Ordinal))
                    {
                        var companions = consumers[cohort.Key];
                        if (!companions.Any() || !Unambiguous(cohort, original) || !Unambiguous(companions, original)) continue;
                        var geometryPrograms = companions.GroupBy(g => g.Index).Select(g => g.First().Program).ToArray();
                        var derivatives = new Dictionary<int, byte[]>();
                        foreach (var hull in cohort)
                        {
                            if (derivatives.ContainsKey(hull.Index)) continue;
                            byte[] executable = Prove(hull.Program, geometryPrograms);
                            if (executable == null) { derivatives = null; break; }
                            derivatives.Add(hull.Index, executable);
                        }
                        if (derivatives == null) continue;

                        foreach (var hull in cohort)
                        {
                            byte[] executable = derivatives[hull.Index];
                            if (!replacements.TryGetValue(hull.Index, out var replacement))
                            {
                                byte[] encoded = Encode(hull.Program, original[hull.Index], executable);
                                var key = new DxbcParsingScope.ByteKey(encoded);
                                if (!appended.TryGetValue(key, out int index))
                                {
                                    index = output.Count;
                                    appended.Add(key, index);
                                    output.Add(encoded);
                                }
                                replacement = (index, executable);
                                replacements.Add(hull.Index, replacement);
                            }
                            else RequirePreserved(replacement.Executable.SequenceEqual(executable), "A shared hull program has conflicting topology repairs");
                            SetNumber(Field(hull.Record, "m_BlobIndex"), replacement.Index);
                        }
                    }

                    Selector[] ReadSelectors(List<AssetTypeValueField> records, uint expectedType)
                    {
                        RequireLimit(records.Count <= UnityProgramTable.MaximumInputProgramCount, "Topology repair stage variant limit exceeded");
                        var selectors = new Selector[records.Count];
                        for (int i = 0; i < records.Count; i++)
                        {
                            var row = records[i];
                            long index = Number(row, "m_BlobIndex"), type = Number(row, "m_GpuProgramType");
                            RequireValid(index >= 0 && index < original.Count, "Invalid topology repair program index");
                            Require(type == expectedType || expectedType == GeometrySm5 && type == GeometrySm4,
                                "Topology repair stage/model is unsupported");
                            var program = programs[index] ?? (programs[index] = UnityProgram.Parse(original[(int)index]));
                            RequireValid(schema.SupportsEnvelope(program.Version) && program.ProgramType == type,
                                "Topology repair envelope stage/model mismatch");
                            program.RequireMetadataModel();
                            var keys = Items(row, schema.HasLocalKeywordArrays ? "m_GlobalKeywordIndices" : "m_KeywordIndices").Select(Number).ToArray();
                            var localKeys = schema.HasLocalKeywordArrays ? Items(row, "m_LocalKeywordIndices").Select(Number).ToArray() : System.Array.Empty<long>();
                            RequireValid(keys.SequenceEqual(ReadKeys(program.Keywords)) && localKeys.SequenceEqual(ReadKeys(program.LocalKeywords))
                                && keys.Concat(localKeys).Distinct().Count() == keys.Length + localKeys.Length,
                                "Topology repair selector metadata/envelope mismatch");
                            long tier = Number(row, "m_ShaderHardwareTier");
                            Require(tier >= 0 && tier <= 3, "Topology repair hardware tier is unsupported");
                            selectors[i] = new Selector { Record = row, Index = (int)index, Tier = tier, Global = keys, Local = localKeys,
                                Program = program, MonoOrSpi = program.Keywords.All(k => !IsStereo(k) || k == Spi) && !program.LocalKeywords.Any(IsStereo) };
                        }
                        return selectors;
                    }

                    IEnumerable<long> ReadKeys(string[] keywords)
                    {
                        // Resolve using the pass-local indices and compare in authored order.
                        foreach (string keyword in keywords)
                        {
                            RequireValid(names.TryGetValue(keyword, out long index) && keyword.Length != 0, "Missing topology repair keyword name");
                            yield return index;
                        }
                    }
                }

                if (appended.Count == 0) return false;
                layout.Write(output);
                repaired = result;
                repairedPrograms = appended.Count;
                return true;
            }
            catch (UnsupportedShaderException) { return false; }
        }

        private static bool IsStereo(string keyword) => keyword.StartsWith("STEREO_", StringComparison.Ordinal)
            || keyword.StartsWith("UNITY_STEREO_", StringComparison.Ordinal)
            || keyword.StartsWith("UNITY_SINGLE_PASS_", StringComparison.Ordinal);

        private static bool Unambiguous(IEnumerable<Selector> selectors, IReadOnlyList<byte[]> programs)
        {
            foreach (var group in selectors.GroupBy(s => ShaderHardwareTierPairing.Family(s.Tier, s.Global, s.Local), StringComparer.Ordinal))
            {
                var first = group.First();
                if (!group.Skip(1).Any()) continue;
                var metadata = first.Record.WriteToByteArray(false);
                foreach (var duplicate in group.Skip(1))
                {
                    var row = duplicate.Record;
                    if (duplicate.Index != first.Index)
                    {
                        if (!programs[duplicate.Index].SequenceEqual(programs[first.Index])) return false;
                        row = row.Clone();
                        SetNumber(Field(row, "m_BlobIndex"), first.Index);
                    }
                    if (!row.WriteToByteArray(false).SequenceEqual(metadata)) return false;
                }
            }
            return true;
        }

        private static byte[] Prove(UnityProgram hull, UnityProgram[] geometries)
        {
            byte[] derivative = null;
            foreach (var geometry in geometries)
            {
                var result = D3D11OriginalSpiPointTopology.Convert(hull.Dxbc, geometry.Dxbc);
                if (result.RejectionKind == ProgramRejectionKind.Unsupported) return null;
                RequireProgram(result.RejectionKind, "Topology repair DXBC: " + string.Join("; ", result.Diagnostics));
                if (!result.Success || derivative != null && !derivative.SequenceEqual(result.Program)) return null;
                derivative = result.Program;
            }
            return derivative;
        }

        private static byte[] Encode(UnityProgram envelope, byte[] original, byte[] executable)
        {
            RequirePreserved(envelope.Encode().SequenceEqual(original), "Topology repair source envelope cannot round-trip exactly");
            byte[] old = envelope.Dxbc;
            try
            {
                envelope.Dxbc = executable;
                return envelope.Encode();
            }
            finally { envelope.Dxbc = old; }
        }
    }
}
