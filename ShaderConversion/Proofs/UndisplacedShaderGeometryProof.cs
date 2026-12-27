using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using static ShaderConversion.Core.DxbcFormat;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Optional whole-Shader evidence that every stored vertex variant preserves mesh position before its object and camera transforms.</summary>
    /// <remarks>This supports current CPU geometry framing only. It grants no loading, matrix delivery, rendering or production admission.</remarks>
    public sealed class UndisplacedShaderGeometryProof
    {
        private const int MaximumArchiveBytes = 64 * 1024 * 1024;
        private readonly ShaderConversionReport report;
        private readonly string member;
        private readonly long shader;
        private readonly int originalCount, outputCount;
        private readonly string[] programs;
        private UndisplacedShaderGeometryProof(ShaderConversionReport report, IEnumerable<string> programs)
        { this.report = report; member = report.SerializedFile; shader = report.ShaderPathId;
            originalCount = report.OriginalProgramCount; outputCount = report.OutputProgramCount; this.programs = programs.ToArray(); }
        /// <summary>Exact compiled vertex program identities inspected in the immutable proof.</summary>
        public IReadOnlyList<string> ProgramIdentities => System.Array.AsReadOnly(programs);
        /// <summary>Checks the unchanged report identity retained by this proof.</summary>
        public bool Matches(ShaderConversionReport candidate) => ReferenceEquals(candidate, report)
            && candidate.SerializedFile == member && candidate.ShaderPathId == shader
            && candidate.OriginalProgramCount == originalCount && candidate.OutputProgramCount == outputCount;

        /// <summary>Tries optional affine-position evidence for exact reports sharing an already verified converted artifact.</summary>
        /// <param name="artifact">Converter-owned artifact bytes, stable for this synchronous call; not retained.</param>
        /// <param name="reports">Exact member/Shader reports from this artifact, stable throughout proof use.</param>
        /// <returns>Only completely proved reports. Unsupported or unavailable evidence is omitted without changing runtime admission.</returns>
        /// <remarks>The optional reader bounds both stored and expanded archive payloads to 64 MiB, block-info metadata to 32 MiB,
        /// each program table to the existing 64 MiB parser limit, and vertex bytecode to 1 MiB/32768 code tokens/4096 instructions.
        /// Larger assets keep their existing framing.</remarks>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static IReadOnlyDictionary<ShaderConversionReport, UndisplacedShaderGeometryProof> TryRead(
            byte[] artifact, IEnumerable<ShaderConversionReport> reports)
        {
            if (artifact == null || reports == null) throw new ArgumentNullException();
            var result = new Dictionary<ShaderConversionReport, UndisplacedShaderGeometryProof>();
            if (artifact.Length < 32 || artifact.Length > MaximumArchiveBytes) return result;
            var selected = reports.Where(report => report != null && !string.IsNullOrEmpty(report.SerializedFile)).Distinct().ToArray();
            if (selected.Length == 0) return result;
            var manager = new AssetsManager();
            try
            {
                using (var reader = new AssetsFileReader(new MemoryStream(artifact, false)))
                {
                    var header = new AssetBundleHeader(); header.Read(reader);
                    if (header.Signature != "UnityFS" || header.Version < 6 || header.Version > 8
                        || header.FileStreamHeader.TotalFileSize != artifact.Length || header.FileStreamHeader.DecompressedSize > 32 * 1024 * 1024
                        || header.FileStreamHeader.CompressedSize > artifact.Length) return result;
                }
                var bundle = manager.LoadBundleFile(new MemoryStream(artifact, false), "geometry-framing-proof", false);
                if (bundle.file.BlockAndDirInfo.BlockInfos.Sum(block => (long)block.DecompressedSize) > MaximumArchiveBytes) return result;
                if (bundle.file.DataIsCompressed)
                {
                    using (var unpacked = new ConversionWriteStream(MaximumArchiveBytes + 32 * 1024 * 1024 + 4096, "Geometry framing archive"))
                    {
                        using (var writer = new AssetsFileWriter(unpacked)) bundle.file.Unpack(writer);
                        bundle = manager.LoadBundleFile(new MemoryStream(unpacked.GetBuffer(), 0, checked((int)unpacked.Length), false), "geometry-framing-proof.unpacked", false);
                    }
                }
                if (bundle.file.BlockAndDirInfo.DirectoryInfos.Select(member => member.Name).Distinct(StringComparer.Ordinal).Count()
                    != bundle.file.BlockAndDirInfo.DirectoryInfos.Count) return result;
                foreach (var group in selected.GroupBy(report => report.SerializedFile))
                {
                    var members = Enumerable.Range(0, bundle.file.BlockAndDirInfo.DirectoryInfos.Count)
                        .Where(index => bundle.file.GetFileName(index) == group.Key).ToArray();
                    if (members.Length != 1) continue;
                    var assets = manager.LoadAssetsFileFromBundle(bundle, members[0], false);
                    if (!assets.file.Metadata.TypeTreeEnabled) continue;
                    foreach (var report in group)
                    {
                        try
                        {
                            var infos = assets.file.GetAssetsOfType(AssetClassID.Shader).Where(info => info.PathId == report.ShaderPathId).ToArray();
                            if (infos.Length != 1 || infos[0].ByteSize > 64 * 1024 * 1024) continue;
                            var proof = Read(manager.GetBaseField(assets, infos[0]), assets.file.Metadata.UnityVersion, report);
                            if (proof != null) result.Add(report, proof);
                        }
                        catch (Exception failure) when (Unavailable(failure)) { }
                    }
                }
            }
            catch (Exception failure) when (Unavailable(failure)) { }
            finally { manager.UnloadAll(); }
            return result;
        }
        // This is optional framing evidence, never a substitute for the normal artifact/runtime validators.
        private static bool Unavailable(Exception failure) => failure is UnsupportedShaderException || failure is UnsupportedProgramException
            || failure is IOException || failure is ArgumentException || failure is KeyNotFoundException
            || failure is OverflowException || failure is InvalidOperationException;
        private static UndisplacedShaderGeometryProof Read(AssetTypeValueField tree, string version, ShaderConversionReport report)
        {
            var schema = ShaderSerializationSchema.Read(tree);
            if (schema.IsPlayer) return null;
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            if (subs.Count != 1 || Items(subs[0], "m_Passes").Count != 1 || Text(form, "m_FallbackName") != "") return null;
            var pass = Items(subs[0], "m_Passes")[0];
            if (Number(pass, "m_Type") != 0 || Text(pass, "m_UseName") != "" || Text(pass, "m_TextureName") != ""
                || LegacyUnlitRule.HasProceduralInstancingVariant(pass)) return null;
            var layout = ShaderProgramLayout.Read(tree, schema.EntrySize, version, true);
            if (layout.IsMixed || layout.TargetPrograms.Count != report.OutputProgramCount || report.OriginalProgramCount <= 0
                || report.OriginalProgramCount > report.OutputProgramCount) return null;
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
            var covered = new HashSet<int>(); var proofs = new List<string>();
            foreach (string stage in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" })
            {
                if (!pass.Children.Any(child => child.FieldName == stage)) continue;
                var records = Items(Field(pass, stage), "m_SubPrograms");
                if (stage != "progVertex" && stage != "progFragment" && records.Count != 0) return null;
                if ((stage == "progVertex" || stage == "progFragment") && records.Count == 0) return null;
                foreach (var record in records)
                {
                    int index = checked((int)Number(record, "m_BlobIndex"));
                    if (index < 0 || index >= layout.TargetPrograms.Count) return null;
                    covered.Add(index);
                    var envelope = UnityProgram.Parse(layout.TargetPrograms[index]);
                    var keys = Items(record, schema.EntrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(Number).Select(i => names[i]);
                    if (!envelope.Keywords.SequenceEqual(keys) || schema.EntrySize == 12
                        && !envelope.LocalKeywords.SequenceEqual(Items(record, "m_LocalKeywordIndices").Select(Number).Select(i => names[i]))) return null;
                    if (stage != "progVertex") continue;
                    if (envelope.ProgramType != 15 || !AffinePosition(record, names, envelope.Dxbc)) return null;
                    proofs.Add(index + ":" + Hash(envelope.Dxbc));
                }
            }
            return covered.SetEquals(Enumerable.Range(0, layout.TargetPrograms.Count)) && proofs.Count != 0
                ? new UndisplacedShaderGeometryProof(report, proofs) : null;
        }

        private sealed class Expression
        {
            internal string Kind;
            internal uint Register, Row, Literal;
            internal int Component;
            internal Expression A, B, Index;
        }
        private static readonly Expression Unknown = new Expression { Kind = "unknown" };
        private sealed class MatrixField
        {
            internal string Name;
            internal uint Register, Row;
            internal int Count;
        }
        private static bool AffinePosition(AssetTypeValueField record, Dictionary<long, string> names, byte[] dxbc)
        {
            if (dxbc.Length > 1024 * 1024) return false;
            var sections = ParseContainer(dxbc);
            var code = DxbcProgramModel.ShaderSection(sections);
            if (code.Data.Length > 32768 * 4 || !D3D11ProgramValidator.Validate(dxbc).Success) return false;
            var inputs = DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data);
            var outputs = DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data);
            var positions = inputs.Where(s => s.Name.Equals("POSITION", StringComparison.OrdinalIgnoreCase) && s.SemanticIndex == 0
                && s.SystemValue == 0 && s.ComponentType == 3 && (s.Mask & 7) == 7).ToArray();
            var targets = outputs.Where(s => s.SystemValue == Position && s.ComponentType == 3 && s.Mask == 15).ToArray();
            var maps = Items(Field(record, "m_Channels"), "m_Channels");
            if (positions.Length != 1 || targets.Length != 1
                || inputs.Count(input => input.Name.Equals("POSITION", StringComparison.OrdinalIgnoreCase) && input.SemanticIndex == 0) != 1
                || maps.Count(map => Number(map, "source") == 0) != 1 || maps.Count(map => Number(map, "target") == 0) != 1
                || !maps.Any(map => Number(map, "source") == 0 && Number(map, "target") == 0)) return false;
            var bindingRows = Items(record, "m_ConstantBufferBindings");
            if (bindingRows.GroupBy(b => Number(b, "m_NameIndex")).Any(g => g.Count() != 1)
                || bindingRows.GroupBy(b => Number(b, "m_Index")).Any(g => g.Count() != 1)) return false;
            var matrices = new List<MatrixField>(); var eyes = new List<Tuple<uint, uint, int>>();
            foreach (var group in Items(record, "m_ConstantBuffers"))
            {
                var bindings = bindingRows.Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                if (bindings.Length != 1) return false;
                uint slot = checked((uint)Number(bindings[0], "m_Index"));
                foreach (var field in Items(group, "m_MatrixParams"))
                {
                    string name = names[Number(field, "m_NameIndex")];
                    if (name != "unity_ObjectToWorld" && name != "unity_MatrixVP" && name != "unity_StereoMatrixVP") continue;
                    int at = checked((int)Number(field, "m_Index")), count = checked((int)Number(field, "m_ArraySize"));
                    if (Number(field, "m_Type") != 0 || Number(field, "m_RowCount") != 4 || at < 0 || at % 16 != 0
                        || count != 0 && count != 2 || at + 64L * Math.Max(1, count) > Number(group, "m_Size")) return false;
                    matrices.Add(new MatrixField { Name = name, Register = slot, Row = (uint)(at / 16), Count = Math.Max(1, count) });
                }
                foreach (var field in Items(group, "m_VectorParams"))
                    if (names[Number(field, "m_NameIndex")] == "unity_StereoEyeIndex" && Number(field, "m_Type") == 1
                        && Number(field, "m_Dim") == 1 && Number(field, "m_ArraySize") == 0)
                    { int at = checked((int)Number(field, "m_Index")); if (at < 0 || at % 4 != 0 || at + 4L > Number(group, "m_Size")) return false;
                        eyes.Add(Tuple.Create(slot, (uint)(at / 16), at / 4 % 4)); }
            }
            if (matrices.Count(m => m.Name == "unity_ObjectToWorld") != 1 || matrices.Any(x => matrices.Any(y => x != y && x.Register == y.Register
                && x.Row < y.Row + y.Count * 4 && y.Row < x.Row + x.Count * 4)) || eyes.Count > 1) return false;
            var shader = DecodeShader(code.Data);
            if (shader.Version >> 16 != 1 || shader.Instructions.Length > 4096) return false;
            var temps = new Dictionary<uint, Expression[]>(); var result = new Expression[] { Unknown, Unknown, Unknown, Unknown };
            Expression ReadOperand(Operand operand, int lane)
            {
                if (operand.Modifier != 0) return Unknown;
                if (operand.Kind == Immediate32) return new Expression { Kind = "literal", Literal = operand.Literals[operand.Literals.Length == 1 ? 0 : lane] };
                int component = operand.Selection == 2 ? operand.Components & 3 : operand.Selection == 1 ? operand.Components >> (2 * lane) & 3 : -1;
                if (component < 0) return Unknown;
                if (operand.Kind == Temp && operand.Indices.Length == 1 && operand.Indices[0].Relative == null)
                    return temps.TryGetValue(operand.Indices[0].Immediate, out var value) ? value[component] : Unknown;
                if (operand.Kind == Input && operand.Indices.Length == 1 && operand.Indices[0].Relative == null)
                {
                    uint reg = operand.Indices[0].Immediate;
                    if (reg == positions[0].Register && component < 3) return new Expression { Kind = "position", Component = component };
                    if (inputs.Any(i => i.Register == reg && i.SystemValue == InstanceId && i.ComponentType == 1 && i.Mask == 1) && component == 0)
                        return new Expression { Kind = "instance" };
                }
                if (operand.Kind == Cb && operand.Indices[0].Relative == null)
                {
                    uint reg = operand.Indices[0].Immediate, row = operand.Indices[1].Immediate;
                    var index = operand.Indices[1].Relative == null ? null : ReadOperand(operand.Indices[1].Relative, 0);
                    if (index == null && eyes.Any(e => e.Item1 == reg && e.Item2 == row && e.Item3 == component)) return new Expression { Kind = "eye" };
                    return new Expression { Kind = "buffer", Register = reg, Row = row, Component = component, Index = index };
                }
                return Unknown;
            }
            var body = shader.Instructions.Where(i => !IsDeclaration(i.Opcode)).ToArray();
            if (body.Length == 0 || body.Count(i => i.Opcode == Ret) != 1 || body.Last().Opcode != Ret) return false;
            foreach (var instruction in body)
            {
                int destinations = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode);
                if (instruction.Opcode == Ret) continue;
                if (destinations == 0) return false;
                var values = new Expression[] { Unknown, Unknown, Unknown, Unknown };
                bool ordinary = (instruction.Words[0] & 0x2000) == 0;
                for (int lane = 0; lane < 4; lane++)
                {
                    Expression S(int i) => ReadOperand(instruction.Operands[i], lane);
                    if (!ordinary) continue;
                    if (instruction.Opcode == Mov) values[lane] = S(1);
                    else if (instruction.Opcode == Mul) values[lane] = new Expression { Kind = "mul", A = S(1), B = S(2) };
                    else if (instruction.Opcode == Add) values[lane] = new Expression { Kind = "add", A = S(1), B = S(2) };
                    else if (instruction.Opcode == Mad) values[lane] = new Expression { Kind = "add", A = new Expression { Kind = "mul", A = S(1), B = S(2) }, B = S(3) };
                    else if (instruction.Opcode == And && (S(1).Kind == "instance" && S(2).Kind == "literal" && S(2).Literal == 1
                        || S(2).Kind == "instance" && S(1).Kind == "literal" && S(1).Literal == 1)) values[lane] = new Expression { Kind = "eye" };
                    else if (instruction.Opcode == Ishl && S(1).Kind == "eye" && S(2).Kind == "literal" && S(2).Literal == 2)
                        values[lane] = new Expression { Kind = "eye-offset" };
                }
                for (int destination = 0; destination < destinations; destination++)
                {
                    var target = instruction.Operands[destination];
                    if (target.Kind != Temp && target.Kind != Output) continue;
                    if (target.Indices.Length != 1 || target.Indices[0].Relative != null || target.Selection != 0) return false;
                    uint register = target.Indices[0].Immediate; Expression[] current;
                    if (target.Kind == Output) { if (register != targets[0].Register) continue; current = result; }
                    else if (!temps.TryGetValue(register, out current)) temps.Add(register, current = new[] { Unknown, Unknown, Unknown, Unknown });
                    for (int lane = 0; lane < 4; lane++) if ((target.Components & 1 << lane) != 0) current[lane] = destinations == 1 ? values[lane] : Unknown;
                }
            }
            string objectKey = null, viewKey = null;
            for (int lane = 0; lane < 4; lane++)
            {
                var terms = Terms(result[lane]); if (terms == null || terms.Count != 4) return false;
                var rows = new HashSet<int>();
                foreach (var term in terms)
                {
                    if (term.Kind != "mul") return false;
                    bool Match(Expression matrix, Expression world)
                    {
                        if (!Matrix(matrix, false, lane, out var key, out int row) || !World(world, row, out var obj)) return false;
                        if (viewKey != null && viewKey != key || objectKey != null && objectKey != obj || !rows.Add(row)) return false;
                        viewKey = key; objectKey = obj; return true;
                    }
                    if (!Match(term.A, term.B) && !Match(term.B, term.A)) return false;
                }
                if (rows.Count != 4) return false;
            }
            return true;

            bool Matrix(Expression value, bool obj, int component, out string key, out int row)
            {
                key = null; row = -1;
                if (value.Kind != "buffer" || value.Component != component) return false;
                var matches = matrices.Where(m => m.Register == value.Register && value.Row >= m.Row && value.Row < m.Row + m.Count * 4
                    && (obj ? m.Name == "unity_ObjectToWorld" : m.Name == "unity_MatrixVP" || m.Name == "unity_StereoMatrixVP")).ToArray();
                if (matches.Length != 1) return false;
                var field = matches[0]; int relative = checked((int)(value.Row - field.Row));
                if (obj && (field.Count != 1 || value.Index != null) || value.Index != null && (field.Count != 2 || relative >= 4 || value.Index.Kind != "eye-offset")) return false;
                key = field.Name + ":" + field.Register + ":" + field.Row + ":" + relative / 4 + ":" + (value.Index == null ? "fixed" : "eye"); row = relative % 4; return true;
            }
            bool World(Expression value, int component, out string key)
            {
                key = null; var terms = Terms(value); if (terms == null || terms.Count != 4) return false;
                var rows = new HashSet<int>();
                foreach (var term in terms)
                {
                    string found; int row;
                    if (Matrix(term, true, component, out found, out row)) { if (row != 3) return false; }
                    else
                    {
                        if (term.Kind != "mul") return false;
                        Expression position;
                        if (Matrix(term.A, true, component, out found, out row)) position = term.B;
                        else if (Matrix(term.B, true, component, out found, out row)) position = term.A;
                        else return false;
                        if (row >= 3 || position.Kind != "position" || position.Component != row) return false;
                    }
                    if (key != null && key != found || !rows.Add(row)) return false; key = found;
                }
                return rows.Count == 4;
            }
        }
        private static List<Expression> Terms(Expression expression)
        {
            var result = new List<Expression>();
            bool Visit(Expression value, int depth)
            { if (value == null || depth > 32 || result.Count > 4) return false;
                if (value.Kind == "add") return Visit(value.A, depth + 1) && Visit(value.B, depth + 1);
                result.Add(value); return true; }
            return Visit(expression, 0) ? result : null;
        }
        private static string Hash(byte[] bytes) { using (var algorithm = SHA256.Create()) return BitConverter.ToString(algorithm.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
    }
}
