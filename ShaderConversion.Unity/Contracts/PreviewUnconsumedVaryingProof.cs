using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using AssetsTools.NET;
using Dxbc = ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Unity
{
    // A field can remain unserviced only if all added SPI links prove its arithmetic
    // reaches no rasterizer system output or fragment input. Unknown flows keep the gate closed.
    internal static class PreviewUnconsumedVaryingProof
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        private sealed class Program
        {
            internal AssetTypeValueField Record;
            internal byte[] Dxbc;
            internal object[] Instructions;
        }

        internal static PreviewNativeSkinnedReadProof NativeSkinned176(AssetTypeValueField tree,
            ShaderConversionReport report, int passIndex, Dictionary<long, string> names,
            IReadOnlyDictionary<string, AssetTypeValueField[]> selectedRecords, PreviewMonoShaderContract.Buffer draw, int entrySize, bool player,
            PreviewMonoShaderContract.StructuralStageOccurrenceMap geometryOccurrences = null)
            => NativeSkinned176Core(tree, report, passIndex, names, selectedRecords, draw, entrySize, player, geometryOccurrences, true);

        internal static PreviewNativeSkinnedReadProof NativeSkinnedMono176(AssetTypeValueField tree,
            ShaderConversionReport report, int passIndex, Dictionary<long, string> names,
            IReadOnlyDictionary<string, AssetTypeValueField[]> selectedRecords, PreviewMonoShaderContract.Buffer draw, int entrySize, bool player)
            => NativeSkinned176Core(tree, report, passIndex, names, selectedRecords, draw, entrySize, player, null, false);

        private static PreviewNativeSkinnedReadProof NativeSkinned176Core(AssetTypeValueField tree,
            ShaderConversionReport report, int passIndex, Dictionary<long, string> names,
            IReadOnlyDictionary<string, AssetTypeValueField[]> selectedRecords, PreviewMonoShaderContract.Buffer draw, int entrySize, bool player,
            PreviewMonoShaderContract.StructuralStageOccurrenceMap geometryOccurrences, bool stereo)
        {
            bool geometry = geometryOccurrences != null;
            if (draw == null || !PreviewNativePerDrawPrefix.Matches(draw, 176, PreviewNativePerDrawPrefix.Fields.ObjectToWorld,
                PreviewNativePerDrawPrefix.Fields.WorldToObject | PreviewNativePerDrawPrefix.Fields.WorldTransformParams)
                || selectedRecords.Count != (geometry ? 3 : 2) || !selectedRecords.ContainsKey("progVertex") || !selectedRecords.ContainsKey("progFragment")
                || geometry && (!selectedRecords.ContainsKey("progGeometry") || selectedRecords.Values.Any(records => records.Length != 1))
                || report.StageConversions.Count != report.OutputProgramCount - report.OriginalProgramCount) return null;
            if (player) return null;
            var layout = ShaderMetadataAccess.ReadLayout(tree, entrySize, null, true, false, failureContext: "Exact compiled varying proof failed: ");
            var blobs = layout.TargetPrograms.ToArray();
            if (blobs.Length != report.OutputProgramCount) return null;
            var allowed = new int[11]; var observed = new int[11]; var identities = new List<string>();
            foreach (var field in draw.Fields)
                for (int row = field.Offset / 16; row < field.Offset / 16 + (field.Rows == 4 ? 4 : 1); row++) allowed[row] = 15;
            foreach (var stage in selectedRecords)
            foreach (var record in stage.Value)
            {
                int index = PreviewMonoShaderContract.Number(record, "m_BlobIndex"), added = index - report.OriginalProgramCount;
                if (added < 0 || added >= report.StageConversions.Count || index >= blobs.Length) return null;
                var conversion = report.StageConversions[added];
                if (conversion.StereoInstancing != stereo || conversion.Stage != (stage.Key == "progVertex" ? "Vertex" : stage.Key == "progGeometry" ? "Geometry" : "Fragment")
                    || !conversion.OriginalProgramIndex.HasValue || conversion.OriginalProgramIndex < 0
                    || conversion.OriginalProgramIndex >= report.OriginalProgramCount) return null;
                AssetTypeValueField originalRecord = null;
                if (geometry)
                {
                    if (!geometryOccurrences.Expected(report, passIndex, stage.Key).SequenceEqual(new[] { index })) return null;
                    var occurrence = report.StructuralStageOccurrences.Stages[added];
                    var pass = PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Items(
                        PreviewMonoShaderContract.Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[passIndex];
                    originalRecord = PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(pass, stage.Key), "m_SubPrograms")[occurrence.OriginalRecordIndex];
                    // Native DrawRenderer must consume the same source matrix ABI in every stage.
                    foreach (string section in new[] { "m_ConstantBuffers", "m_ConstantBufferBindings" })
                    {
                        var before = PreviewMonoShaderContract.Items(originalRecord, section).Where(item => PreviewMonoShaderContract.Name(item, names) == "UnityPerDraw").ToArray();
                        var after = PreviewMonoShaderContract.Items(record, section).Where(item => PreviewMonoShaderContract.Name(item, names) == "UnityPerDraw").ToArray();
                        if (before.Length != after.Length || before.Length > 1
                            || before.Length == 1 && !before[0].WriteToByteArray(false).SequenceEqual(after[0].WriteToByteArray(false))) return null;
                    }
                }
                var program = ReadProgram(record, blobs);
                string selectedHash = PreviewCameraCaptureArtifact.Hash(program.Dxbc);
                var original = ShaderMetadataAccess.ParseProgram(blobs[conversion.OriginalProgramIndex.Value], failureContext: "Exact compiled varying proof failed: ");
                string originalHash = PreviewCameraCaptureArtifact.Hash(original.Dxbc);
                if (selectedHash != conversion.OutputProgramSha256 || originalHash != conversion.OriginalProgramSha256
                    || !Core.D3D11ProgramValidator.Validate(program.Dxbc).Success) return null;
                if (!NativeSkinnedRecordReads(program, names, allowed, observed)) return null;
                if (geometry && !NativeSkinnedRecordReads(ReadProgram(originalRecord, blobs), names, allowed, observed)) return null;
                identities.Add(stage.Key + ":" + index + ":" + selectedHash + ":source=" + conversion.OriginalProgramIndex
                    + ":" + originalHash + ":record=" + PreviewCameraCaptureArtifact.Hash(record.WriteToByteArray(false))
                    + (geometry ? ":sourceRecord=" + PreviewCameraCaptureArtifact.Hash(originalRecord.WriteToByteArray(false)) : ""));
            }
            return identities.Count == 0 ? null : new PreviewNativeSkinnedReadProof(report, passIndex, draw, identities, observed, geometry);
        }

        private static bool NativeSkinnedRecordReads(Program program, Dictionary<long, string> names, int[] allowed, int[] observed)
        {
            var record = program.Record;
            var bindings = PreviewMonoShaderContract.Items(record, "m_ConstantBufferBindings");
            if (bindings.GroupBy(binding => PreviewMonoShaderContract.Number(binding, "m_Index")).Any(group => group.Count() != 1)) return false;
            var metadata = PreviewMonoShaderContract.Items(record, "m_ConstantBuffers");
            if (bindings.GroupBy(binding => PreviewMonoShaderContract.Name(binding, names), StringComparer.Ordinal).Any(group => group.Count() != 1)
                || metadata.GroupBy(buffer => PreviewMonoShaderContract.Name(buffer, names), StringComparer.Ordinal).Any(group => group.Count() != 1)) return false;
            var known = new Dictionary<int, int>();
            foreach (var binding in bindings)
            {
                string name = PreviewMonoShaderContract.Name(binding, names);
                var declaration = metadata.SingleOrDefault(buffer => PreviewMonoShaderContract.Name(buffer, names) == name);
                if (declaration == null) return false;
                known.Add(PreviewMonoShaderContract.Number(binding, "m_Index"), PreviewMonoShaderContract.Number(declaration, "m_Size") / 16);
            }
            var owners = bindings.Where(binding => PreviewMonoShaderContract.Name(binding, names) == "UnityPerDraw").ToArray();
            var declarations = metadata
                .Where(buffer => PreviewMonoShaderContract.Name(buffer, names) == "UnityPerDraw").ToArray();
            if (owners.Length != declarations.Length || owners.Length > 1) return false;
            int slot = owners.Length == 0 ? -1 : PreviewMonoShaderContract.Number(owners[0], "m_Index");
            return NativeSkinnedReads(program.Instructions, slot, allowed, observed, known);
        }

        internal static bool NativeSkinnedProgramReads(byte[] dxbc, int slot, int[] allowed, int[] observed,
            IReadOnlyDictionary<int, int> known)
        {
            if (!Core.D3D11ProgramValidator.Validate(dxbc).Success) return false;
            var core = typeof(Core.D3D11ProgramValidator).Assembly;
            var sections = Sequence(Invoke(core, "ShaderConversion.Core.DxbcFormat", "ParseContainer", dxbc));
            var code = sections.Single(section => (string)Member(section, "Tag") == "SHDR" || (string)Member(section, "Tag") == "SHEX");
            var shader = Invoke(core, "ShaderConversion.Core.DxbcFormat", "DecodeShader", Member(code, "Data"));
            return NativeSkinnedReads(Sequence(Member(shader, "Instructions")), slot, allowed, observed, known);
        }

        private static bool NativeSkinnedReads(object[] instructions, int slot, int[] allowed, int[] observed, IReadOnlyDictionary<int, int> known)
        {
            // DCL_CONSTANT_BUFFER is part of the existing understood DXBC decoder.
            foreach (var instruction in instructions.Where(instruction => Number(instruction, "Opcode") == 89))
            {
                var operands = Sequence(Member(instruction, "Operands"));
                if (operands.Length != 1 || Number(operands[0], "Kind") != 8) return false;
                var indices = Sequence(Member(operands[0], "Indices"));
                if (indices.Length != 2 || indices.Any(index => Member(index, "Relative") != null)
                    || !known.TryGetValue(Number(indices[0], "Immediate"), out int rows)
                    || Number(indices[1], "Immediate") <= 0 || Number(indices[1], "Immediate") > rows) return false;
            }
            foreach (var operand in instructions.Where(instruction => !Declaration(Number(instruction, "Opcode")))
                .SelectMany(instruction => Sequence(Member(instruction, "Operands"))).SelectMany(Walk).Where(operand => Number(operand, "Kind") == 8))
            {
                var indices = Sequence(Member(operand, "Indices"));
                if (indices.Length != 2 || Member(indices[0], "Relative") != null) return false;
                if (!known.ContainsKey(Number(indices[0], "Immediate"))) return false;
                if (Number(indices[0], "Immediate") != slot) continue;
                if (Member(indices[1], "Relative") != null) return false;
                int row = Number(indices[1], "Immediate"), mask = SelectionMask(operand);
                if (row < 0 || row >= allowed.Length || (mask & ~allowed[row]) != 0) return false;
                observed[row] |= mask;
            }
            return true;
        }

        internal static void MarkUnused(AssetTypeValueField tree, AssetTypeValueField pass, Dictionary<long, string> names,
            bool legacy, PreviewMonoShaderContract.Buffer[] buffers, IReadOnlyDictionary<string, bool> featureStates, List<string> deferred)
        {
            var layout = ShaderMetadataAccess.ReadLayout(tree, legacy ? 8 : 12, legacy ? "2018.1.6f1" : "2019.3.15f1", true, false, failureContext: "Exact compiled varying proof failed: ");
            var programs = layout.TargetPrograms.ToArray();
            var readsByProgramIndex = new Dictionary<int, List<ConstantBufferRead>>();
            var records = new List<(AssetTypeValueField Record, List<ConstantBufferRead> Reads)>();
            var stages = new[] { "progVertex", "progFragment", "progGeometry" }.Where(stage =>
                PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(pass, stage), "m_SubPrograms").Count != 0);
            foreach (string stage in stages)
            {
                var selected = PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(pass, stage), "m_SubPrograms")
                    .Where(record => Keywords(record).Contains(SupportContract.Keyword) && Keywords(record).Contains("STEREO_INSTANCING_ON"))
                    .Where(record => !Keywords(record).Any(keyword => keyword == "INSTANCING_ON" || keyword == "PROCEDURAL_INSTANCING_ON" || keyword == "DOTS_INSTANCING_ON"))
                    .ToArray();
                var domain = new HashSet<string>(selected.SelectMany(Keywords), StringComparer.Ordinal);
                if (featureStates != null) selected = selected.Where(record => featureStates.All(state =>
                    !domain.Contains(state.Key) || Keywords(record).Contains(state.Key) == state.Value)).ToArray();
                if (selected.Length == 0) return;
                foreach (var record in selected)
                {
                    int index = PreviewMonoShaderContract.Number(record, "m_BlobIndex");
                    if (!readsByProgramIndex.TryGetValue(index, out var programReads))
                    {
                        programReads = ReadConstantBufferReads(programs[index]);
                        readsByProgramIndex.Add(index, programReads);
                    }
                    records.Add((record, programReads));
                }
            }
            var reads = records.Select(program => new
            {
                Bindings = PreviewMonoShaderContract.Items(program.Record, "m_ConstantBufferBindings")
                    .ToDictionary(binding => PreviewMonoShaderContract.Name(binding, names), binding => PreviewMonoShaderContract.Number(binding, "m_Index"), StringComparer.Ordinal),
                program.Reads
            }).ToArray();
            foreach (var buffer in buffers.Where(buffer => !buffer.DeferredOriginalInstancing))
                foreach (var field in buffer.Fields)
                {
                    int bytes = field.Count * (field.Rows == 4 ? 64 : field.Count > 1 ? 16 : field.Components * 4);
                    bool used = false;
                    foreach (var program in reads)
                        if (ReadsField(program.Reads, program.Bindings, buffer.Name, field.Offset, bytes)) { used = true; break; }
                    if (used) continue;
                    field.UnreadByProgram = true;
                    deferred.Add("Retained native field " + buffer.Name + "/" + field.Name
                        + ": every selected added SPI executable stage has no read of its metadata byte range; no provider is required for the unused field.");
                }

            string[] Keywords(AssetTypeValueField record) => (legacy ? PreviewMonoShaderContract.Items(record, "m_KeywordIndices")
                : PreviewMonoShaderContract.Items(record, "m_GlobalKeywordIndices").Concat(PreviewMonoShaderContract.Items(record, "m_LocalKeywordIndices")))
                .Select(keyword => names[keyword.AsInt]).ToArray();
        }

        private enum ReadAddress : byte { UnknownRegister, RelativeRow, Direct }

        private readonly struct ConstantBufferRead
        {
            internal readonly uint Register, Row;
            internal readonly int Mask;
            internal readonly ReadAddress Address;

            internal ConstantBufferRead(Dxbc.Operand operand)
            {
                var indices = operand.Indices;
                Address = indices.Length != 2 || indices[0].Relative != null ? ReadAddress.UnknownRegister
                    : indices[1].Relative != null ? ReadAddress.RelativeRow : ReadAddress.Direct;
                Register = Address == ReadAddress.UnknownRegister ? 0 : indices[0].Immediate;
                Row = Address == ReadAddress.Direct ? indices[1].Immediate : 0;
                Mask = Address == ReadAddress.Direct ? SelectionMask(operand.Components, operand.Selection) : 0;
            }
        }

        private static List<ConstantBufferRead> ReadConstantBufferReads(byte[] program)
        {
            const string FailureContext = "Exact compiled varying proof failed: ";
            var dxbc = ShaderMetadataAccess.ParseProgram(program, failureContext: FailureContext).Dxbc;
            Dxbc.Section[] sections;
            try { sections = Dxbc.ParseContainer(dxbc); }
            catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException))
            { throw new InvalidDataException(FailureContext + error.Message, error); }
            var code = sections.Single(section => section.Tag == "SHDR" || section.Tag == "SHEX");
            Dxbc.Shader shader;
            try { shader = Dxbc.DecodeShader(code.Data); }
            catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException))
            { throw new InvalidDataException(FailureContext + error.Message, error); }

            var reads = new List<ConstantBufferRead>();
            foreach (var instruction in shader.Instructions)
                if (!Dxbc.IsDeclaration(instruction.Opcode))
                    foreach (var operand in instruction.Operands)
                        CollectConstantBufferReads(operand, reads);
            return reads;
        }

        private static void CollectConstantBufferReads(Dxbc.Operand operand, List<ConstantBufferRead> reads)
        {
            if (operand.Kind == Dxbc.Cb) reads.Add(new ConstantBufferRead(operand));
            foreach (var index in operand.Indices)
                if (index.Relative != null) CollectConstantBufferReads(index.Relative, reads);
        }

        private static bool ReadsField(List<ConstantBufferRead> reads, IReadOnlyDictionary<string, int> bindings,
            string buffer, int offset, int bytes)
        {
            bool bound = bindings.TryGetValue(buffer, out int slot);
            foreach (var read in reads)
            {
                // Keep the traversal and checked index interpretation of the original proof.
                if (read.Address == ReadAddress.UnknownRegister) return true;
                if (!bound || checked((int)read.Register) != slot) continue;
                if (read.Address == ReadAddress.RelativeRow) return true;
                long row = (long)checked((int)read.Row) * 16;
                for (int lane = 0; lane < 4; lane++)
                    if ((read.Mask & 1 << lane) != 0 && row + lane * 4 >= offset && row + lane * 4 < (long)offset + bytes) return true;
            }
            return false;
        }

        internal static void Mark(AssetTypeValueField tree, AssetTypeValueField pass, Dictionary<long, string> names,
            bool legacy, PreviewMonoShaderContract.Buffer[] buffers, List<string> deferred)
        {
            // This proof links vertex outputs directly to fragment inputs. An intervening
            // geometry stage requires its own data-flow proof; executable-unread still checks it.
            if (PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(pass, "progGeometry"), "m_SubPrograms").Count != 0) return;
            var candidates = buffers.Where(b => b.Name == "$Globals").SelectMany(b => b.Fields)
                .Where(f => f.Type == 0 && f.Count == 1 && f.Rows == 0
                    && (f.Name == "_CustomFogTextureToScreenRatio" && f.Components == 2
                        || f.Name == "_StereoCameraEyeOffset" && f.Components == 1)).ToArray();
            if (candidates.Length == 0) return;
            var pure = typeof(ShaderConversionReport).Assembly;
            var layout = ShaderMetadataAccess.ReadLayout(tree, legacy ? 8 : 12, legacy ? "2018.1.6f1" : "2019.3.15f1", true, false, failureContext: "Exact compiled varying proof failed: ");
            var programs = layout.TargetPrograms.ToArray();
            var vertices = Records("progVertex"); var fragments = Records("progFragment");
            if (vertices.Length == 0 || fragments.Length == 0) return;
            foreach (var field in candidates)
            {
                if (vertices.Any(p => AmbiguousFieldIndex(p)) || fragments.Any(p => !ExcludesField(p, field))) continue;
                bool read = false, safe = true;
                foreach (var vertex in vertices)
                {
                    int? slot = Slot(vertex.Record); if (!slot.HasValue) continue;
                    var proof = Core.D3D11ProgramRetargeter.ValidateUnobservableVertexField(vertex.Dxbc,
                        fragments.Select(fragment => fragment.Dxbc).ToArray(), slot.Value, field.Offset, field.Components * 4, out bool vertexRead);
                    if (proof.RejectionKind == Core.ProgramRejectionKind.InvalidData || proof.RejectionKind == Core.ProgramRejectionKind.ResourceLimit)
                        throw new InvalidDataException("Exact compiled varying proof failed: " + string.Join("; ", proof.Diagnostics));
                    if (!proof.Success) { safe = false; break; }
                    read |= vertexRead;
                }
                if (!safe || !read) continue;
                field.UnconsumedVarying = true;
                deferred.Add("Unfulfilled native field $Globals/" + field.Name
                    + ": every converted SPI vertex/fragment link proves its reads reach only unconsumed varyings."
                    + " No original provider, value or eye-offset alias is supplied; bytecode and field layout remain unchanged.");
            }

            Program[] Records(string stage) => PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(pass, stage), "m_SubPrograms")
                .Where(r => Keywords(r).Contains(SupportContract.Keyword) && Keywords(r).Contains("STEREO_INSTANCING_ON"))
                .Where(r => !Keywords(r).Any(k => k == "INSTANCING_ON" || k == "PROCEDURAL_INSTANCING_ON" || k == "DOTS_INSTANCING_ON"))
                .Select(r => ReadProgram(r, programs)).ToArray();
            string[] Keywords(AssetTypeValueField record) => (legacy ? PreviewMonoShaderContract.Items(record, "m_KeywordIndices")
                : PreviewMonoShaderContract.Items(record, "m_GlobalKeywordIndices").Concat(PreviewMonoShaderContract.Items(record, "m_LocalKeywordIndices")))
                .Select(k => names[k.AsInt]).ToArray();

            bool AmbiguousFieldIndex(Program p)
            {
                int? slot = Slot(p.Record);
                return slot.HasValue && p.Instructions.Where(i => !Declaration(Number(i, "Opcode")))
                    .SelectMany(i => Sequence(Member(i, "Operands"))).SelectMany(Walk).Any(o =>
                    {
                        var indices = Sequence(Member(o, "Indices"));
                        return Number(o, "Kind") == 8 && indices.Length == 2
                            && Number(indices[0], "Immediate") == slot.Value && indices.Any(index => Member(index, "Relative") != null);
                    });
            }
            bool ExcludesField(Program p, PreviewMonoShaderContract.Field field)
            {
                int? slot = Slot(p.Record);
                return !slot.HasValue || Core.D3D11ProgramRetargeter.ValidateUnreadFragmentField(p.Dxbc,
                    slot.Value, field.Offset, field.Components * 4).Success;
            }
            int? Slot(AssetTypeValueField record)
            {
                var binding = PreviewMonoShaderContract.Items(record, "m_ConstantBufferBindings")
                    .SingleOrDefault(b => PreviewMonoShaderContract.Name(b, names) == "$Globals");
                return binding == null ? (int?)null : PreviewMonoShaderContract.Number(binding, "m_Index");
            }

        }

        private static bool Declaration(int opcode) => (bool)Invoke(typeof(Core.D3D11ProgramValidator).Assembly, "ShaderConversion.Core.DxbcFormat", "IsDeclaration", opcode);
        private static int SelectionMask(object operand)
            => SelectionMask(Number(operand, "Components"), Number(operand, "Selection"));
        private static int SelectionMask(int components, int selection)
        {
            if (selection == 0) return components;
            if (selection == 2) return 1 << components;
            if (selection != 1) return 15;
            int mask = 0; for (int lane = 0; lane < 4; lane++) mask |= 1 << (components >> (lane * 2) & 3);
            return mask;
        }
        private static IEnumerable<object> Walk(object operand)
        {
            yield return operand;
            foreach (var index in Sequence(Member(operand, "Indices")))
                if (Member(index, "Relative") is object relative) foreach (var child in Walk(relative)) yield return child;
        }
        private static Program ReadProgram(AssetTypeValueField record, byte[][] programs)
        {
            var pure = typeof(ShaderConversionReport).Assembly; var core = typeof(Core.D3D11ProgramValidator).Assembly;
            var unity = ShaderMetadataAccess.ParseProgram(programs[PreviewMonoShaderContract.Number(record, "m_BlobIndex")], failureContext: "Exact compiled varying proof failed: ");
            var sections = Sequence(Invoke(core, "ShaderConversion.Core.DxbcFormat", "ParseContainer", unity.Dxbc));
            var code = sections.Single(s => (string)Member(s, "Tag") == "SHDR" || (string)Member(s, "Tag") == "SHEX");
            var shader = Invoke(core, "ShaderConversion.Core.DxbcFormat", "DecodeShader", Member(code, "Data"));
            return new Program { Record = record, Dxbc = unity.Dxbc,
                Instructions = Sequence(Member(shader, "Instructions")) };
        }
        private static object Invoke(Assembly assembly, string type, string method, params object[] args)
        {
            try { return assembly.GetType(type, true).GetMethod(method, Flags).Invoke(null, args); }
            catch (TargetInvocationException error) { throw new InvalidDataException("Exact compiled varying proof failed: " + error.InnerException?.Message, error.InnerException); }
        }
        private static object Member(object value, string name) => value.GetType().GetField(name, Flags)?.GetValue(value)
            ?? value.GetType().GetProperty(name, Flags)?.GetValue(value);
        private static object[] Sequence(object value) => ((IEnumerable)value).Cast<object>().ToArray();
        private static int Number(object value, string name) => Convert.ToInt32(Member(value, name));
    }
}
