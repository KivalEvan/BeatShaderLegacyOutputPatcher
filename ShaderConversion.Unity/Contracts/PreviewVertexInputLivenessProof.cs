using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Unity
{
    // Optional evidence only. Preserve every channel and instruction; a consumer may
    // waive a producer only for this exact selected contract's proved dead input.
    internal static class PreviewVertexInputLivenessProof
    {
        internal sealed class Evidence
        {
            internal int Channel;
            internal string Semantic;
            internal int SemanticIndex;
            internal object[] Links;
            internal string Proof = "Component-aware compiled linear vertex flow reaches no rasterizer/system output or consumed fragment semantic component";
            internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
            {
                ["SourceChannel"] = Channel, ["Semantic"] = Semantic, ["SemanticIndex"] = SemanticIndex,
                ["SelectedStageLinks"] = Links, ["Proof"] = Proof,
                ["OriginalChannelsAndProgramsRetained"] = true, ["InputValueOrStreamSupplied"] = false
            };
        }
        internal sealed class NativeLineEvidence
        {
            private readonly ShaderConversionReport report;
            private readonly int pass;
            private readonly int[] channels;
            private readonly object[] programs;
            private readonly string sourceVersion;
            internal NativeLineEvidence(ShaderConversionReport report, int pass, int[] channels, object[] programs, string sourceVersion)
            { this.report = report; this.pass = pass; this.channels = channels; this.programs = programs; this.sourceVersion = sourceVersion; }
            internal bool Matches(PreviewMonoShaderContract contract) => ReferenceEquals(report, contract.Report) && pass == contract.PassIndex
                && new HashSet<int>(channels).SetEquals(contract.Channels);
            internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
            {
                ["SourceVersion"] = sourceVersion, ["PassIndex"] = pass, ["SelectedVertexPrograms"] = programs,
                ["PositionDelivery"] = "Current native LineRenderer homogeneous POSITION, original points and generated topology unchanged",
                ["MissingAttributePolicy"] = "Only exact selected-link unobservable inputs may lack a native line attribute; no normal, tangent, UV or value is supplied"
            };
        }

        internal static NativeLineEvidence ReadNativeLine(AssetTypeValueField tree, bool legacy, Dictionary<long, string> names,
            IReadOnlyDictionary<string, AssetTypeValueField[]> selected, IReadOnlyDictionary<int, Evidence> unconsumed,
            ShaderConversionReport report, int pass, string sourceVersion)
        {
            if (string.IsNullOrEmpty(sourceVersion)) return null;
            try
            {
                var layout = ShaderMetadataAccess.ReadLayout(tree, legacy ? 8 : 12, sourceVersion, true, false, failureContext: "Compiled vertex-input liveness proof failed: ");
                var blobs = layout.TargetPrograms.ToArray(); var programs = new List<object>(); var channels = new HashSet<int>();
                if (selected["progVertex"].Length == 0 || selected["progFragment"].Length == 0) return null;
                foreach (var record in selected["progVertex"])
                {
                    int blob = Number(record, "m_BlobIndex");
                    var envelope = ShaderMetadataAccess.ParseProgram(blobs[blob], failureContext: "Compiled vertex-input liveness proof failed: ");
                    var dxbc = envelope.Dxbc;
                    if (!Core.D3D11ProgramValidator.Validate(dxbc).Success) return null;
                    var program = Decode(dxbc); if (!UniqueSemantics(program.Inputs)) return null;
                    var maps = Channels(record).ToArray(); foreach (var map in maps) channels.Add(Number(map, "source"));
                    if (maps.Count(map => Number(map, "source") == 0 && Number(map, "target") == 0) != 1) return null;
                    var inputs = new List<object>();
                    foreach (var input in program.Inputs)
                    {
                        if (!program.TryReadInput(input.Register, out int read) || (read & ~input.Mask) != 0) return null;
                        int system = checked((int)input.SystemValue), type = checked((int)input.ComponentType), index = checked((int)input.SemanticIndex);
                        string semantic = input.Name; bool dead = false;
                        if (read != 0 && system != 0)
                        {
                            if (system != 8 || type != 1 || index != 0 || !semantic.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)
                                || read != 1 || input.Mask != 1) return null;
                        }
                        else if (read != 0)
                        {
                            var mapped = maps.Where(map => Target(Number(map, "target"), out string name, out int si)
                                && semantic.Equals(name, StringComparison.OrdinalIgnoreCase) && index == si).ToArray();
                            if (mapped.Length != 1) return null;
                            int source = Number(mapped[0], "source");
                            dead = unconsumed != null && unconsumed.TryGetValue(source, out var proof)
                                && proof.Semantic.Equals(semantic, StringComparison.OrdinalIgnoreCase) && proof.SemanticIndex == index;
                            // POSITION.w remains the engine's homogeneous position component.
                            // Only UV0.xy and the native gradient color have additional line producers.
                            bool native = type == 3 && index == 0 && (source == 0 && semantic.Equals("POSITION", StringComparison.OrdinalIgnoreCase) && (read & ~15) == 0
                                || source == 3 && semantic.Equals("COLOR", StringComparison.OrdinalIgnoreCase) && (read & ~15) == 0
                                || source == 4 && semantic.Equals("TEXCOORD", StringComparison.OrdinalIgnoreCase) && (read & ~3) == 0);
                            if (!native && !dead) return null;
                        }
                        inputs.Add(new { Semantic = semantic, SemanticIndex = index, ComponentType = type, SystemValue = system, ConsumedMask = read, ProvedUnobservable = dead });
                    }
                    programs.Add(new { BlobIndex = blob, DxbcSha256 = program.Hash, Inputs = inputs.ToArray() });
                }
                return new NativeLineEvidence(report, pass, channels.OrderBy(channel => channel).ToArray(), programs.ToArray(), sourceVersion);
            }
            catch (InvalidDataException) { return null; }
        }
        private sealed class Program
        {
            internal AssetTypeValueField Record;
            internal string[] Keywords;
            internal string Hash;
            internal Instruction[] Instructions;
            internal SignatureElement[] Inputs, Outputs;
            private Dictionary<uint, int> inputReads, declaredInputs, declaredOutputs;
            private bool invalidInputIndex;

            internal Dictionary<uint, int> DeclaredInputs => declaredInputs ?? (declaredInputs = SignatureMasks(Inputs));
            internal Dictionary<uint, int> DeclaredOutputs => declaredOutputs ?? (declaredOutputs = SignatureMasks(Outputs));

            internal bool TryReadInput(uint register, out int mask)
            {
                if (inputReads == null)
                {
                    inputReads = new Dictionary<uint, int>();
                    invalidInputIndex = !CollectInputReads(Instructions, inputReads);
                }
                mask = 0;
                return !invalidInputIndex && (!inputReads.TryGetValue(register, out mask) || mask >= 0);
            }
        }

        internal static IReadOnlyDictionary<int, Evidence> Read(AssetTypeValueField tree, bool legacy,
            Dictionary<long, string> names, IReadOnlyDictionary<string, AssetTypeValueField[]> selected)
            => Read(tree, legacy, names, selected, null);

        internal static IReadOnlyDictionary<int, Evidence> Read(AssetTypeValueField tree, bool legacy,
            Dictionary<long, string> names, IReadOnlyDictionary<string, AssetTypeValueField[]> selected, string sourceVersion)
        {
            try { return ReadCore(tree, legacy, names, selected, sourceVersion); }
            catch (InvalidDataException) { return new Dictionary<int, Evidence>(); }
        }
        private static IReadOnlyDictionary<int, Evidence> ReadCore(AssetTypeValueField tree, bool legacy,
            Dictionary<long, string> names, IReadOnlyDictionary<string, AssetTypeValueField[]> selected, string sourceVersion)
        {
            var result = new Dictionary<int, Evidence>();
            var layout = ShaderMetadataAccess.ReadLayout(tree, legacy ? 8 : 12, sourceVersion ?? (legacy ? "2018.1.6f1" : "2019.3.15f1"), true, false, failureContext: "Compiled vertex-input liveness proof failed: ");
            var blobs = layout.TargetPrograms.ToArray();
            var vertices = selected["progVertex"].Select(Read).ToArray();
            var pixels = selected["progFragment"].Select(Read).ToArray();
            if (vertices.Length == 0 || pixels.Length == 0) return result;
            var common = new HashSet<string>(vertices.SelectMany(program => program.Keywords), StringComparer.Ordinal);
            common.IntersectWith(pixels.SelectMany(program => program.Keywords));
            bool Linked(Program vertex, Program pixel) => Number(vertex.Record, "m_ShaderHardwareTier") == Number(pixel.Record, "m_ShaderHardwareTier")
                && new HashSet<string>(vertex.Keywords.Where(common.Contains), StringComparer.Ordinal)
                    .SetEquals(pixel.Keywords.Where(common.Contains));
            if (pixels.Any(pixel => !vertices.Any(vertex => Linked(vertex, pixel)))) return result;
            var channels = vertices.SelectMany(vertex => Channels(vertex.Record)).Select(pair => Number(pair, "source")).Distinct().ToArray();
            foreach (int channel in channels)
            {
                // The established legacy mesh maps distinguish source attributes from
                // shader targets. Unknown target encodings/remaps supply no exemption.
                var links = new List<object>(); string semantic = null; int semanticIndex = 0; bool safe = true;
                foreach (var vertex in vertices)
                {
                    var maps = Channels(vertex.Record).Where(pair => Number(pair, "source") == channel).ToArray();
                    if (maps.Length == 0) continue;
                    if (maps.Length != 1 || !Target(Number(maps[0], "target"), out var name, out int index)) { safe = false; break; }
                    if (semantic != null && (semantic != name || semanticIndex != index)) { safe = false; break; }
                    semantic = name; semanticIndex = index;
                    var consumers = pixels.Where(pixel => Linked(vertex, pixel)).ToArray();
                    if (consumers.Length == 0) { safe = false; break; }
                    foreach (var pixel in consumers)
                    {
                        if (!Analyze(vertex, pixel, name, index, out var outputs)) { safe = false; break; }
                        links.Add(new Dictionary<string, object>
                        {
                            ["VertexBlobIndex"] = Number(vertex.Record, "m_BlobIndex"), ["FragmentBlobIndex"] = Number(pixel.Record, "m_BlobIndex"),
                            ["VertexDxbcSha256"] = vertex.Hash, ["FragmentDxbcSha256"] = pixel.Hash,
                            ["VertexKeywords"] = vertex.Keywords, ["FragmentKeywords"] = pixel.Keywords,
                            ["UnconsumedOutputComponents"] = outputs
                        });
                    }
                    if (!safe) break;
                }
                if (safe && semantic != null && links.Count != 0)
                    result.Add(channel, new Evidence { Channel = channel, Semantic = semantic, SemanticIndex = semanticIndex, Links = links.ToArray() });
            }
            return result;

            Program Read(AssetTypeValueField record)
            {
                var program = Decode(ShaderMetadataAccess.ParseProgram(blobs[Number(record, "m_BlobIndex")], failureContext: "Compiled vertex-input liveness proof failed: ").Dxbc);
                program.Record = record;
                program.Keywords = (legacy ? PreviewMonoShaderContract.Items(record, "m_KeywordIndices")
                    : PreviewMonoShaderContract.Items(record, "m_GlobalKeywordIndices").Concat(PreviewMonoShaderContract.Items(record, "m_LocalKeywordIndices")))
                    .Select(keyword => names[keyword.AsInt]).OrderBy(keyword => keyword, StringComparer.Ordinal).ToArray();
                return program;
            }
        }

        // The caller first proves the exact original/added four-stage chain. A
        // control-point lane unread by both the Hull phases and Domain cannot
        // reach tessellation factors, rasterizer outputs or the linked fragment.
        internal static IReadOnlyDictionary<int, Evidence> ReadTessellation(byte[] vertexBytes, AssetTypeValueField vertexRecord,
            IReadOnlyList<Core.StageInput> hullInputs, IReadOnlyList<Core.StageInput> domainInputs, object stageAssociation, bool geometry = false)
        {
            var result = new Dictionary<int, Evidence>();
            try
            {
                var vertex = Decode(vertexBytes);
                if (!UniqueSemantics(vertex.Inputs) || !UniqueSemantics(vertex.Outputs)
                    || new[] { hullInputs, domainInputs }.Any(inputs => inputs.GroupBy(input => input.Semantic.ToUpperInvariant() + ":" + input.SemanticIndex)
                        .Any(group => group.Count() != 1))) return result;
                var observable = new Dictionary<uint, int>();
                foreach (var output in vertex.Outputs)
                {
                    int mask = checked((int)output.SystemValue) != 0 ? output.Mask : 0;
                    foreach (var input in hullInputs.Concat(domainInputs).Where(input => Same(output, input.Semantic, checked((int)input.SemanticIndex))))
                    {
                        if (!MapLanes(output.Mask, input.SignatureMask, input.ConsumedMask, out int read)) return result;
                        mask |= read;
                    }
                    uint register = output.Register; observable.TryGetValue(register, out int previous); observable[register] = previous | mask;
                }
                foreach (var channel in Channels(vertexRecord).GroupBy(map => Number(map, "source")))
                {
                    var maps = channel.ToArray();
                    if (maps.Length != 1 || !Target(Number(maps[0], "target"), out string semantic, out int index)
                        || !Analyze(vertex, semantic, index, observable, out object[] outputs)) continue;
                    result.Add(channel.Key, new Evidence
                    {
                        Channel = channel.Key, Semantic = semantic, SemanticIndex = index,
                        Proof = "Exact original/added " + (geometry ? "VS-HS-DS-GS-PS" : "VS-HS-DS-PS") + " and physical-eye links qualify; component-aware linear VS flow reaches only control-point lanes unread by every selected Hull phase and Domain",
                        Links = new object[] { new Dictionary<string, object>
                        { [geometry ? "FiveStageAssociation" : "FourStageAssociation"] = stageAssociation, ["UnobservedControlPointComponents"] = outputs } }
                    });
                }
                return result;
            }
            catch (InvalidDataException) { return new Dictionary<int, Evidence>(); }
        }

        private static bool Analyze(Program vertex, Program pixel, string semantic, int semanticIndex, out object[] deadOutputs)
        {
            deadOutputs = Array.Empty<object>();
            if (!UniqueSemantics(vertex.Inputs) || !UniqueSemantics(vertex.Outputs) || !UniqueSemantics(pixel.Inputs)) return false;
            var observable = new Dictionary<uint, int>();
            foreach (var output in vertex.Outputs)
            {
                int mask = checked((int)output.SystemValue) != 0 || output.Name.StartsWith("SV_", StringComparison.OrdinalIgnoreCase)
                    ? output.Mask : 0;
                foreach (var input in pixel.Inputs)
                {
                    if (!Same(output, input.Name, checked((int)input.SemanticIndex))) continue;
                    if (!pixel.TryReadInput(input.Register, out int read)) return false;
                    if (!MapLanes(output.Mask, input.Mask, read, out int mapped)) return false;
                    mask |= mapped;
                }
                uint register = output.Register; observable.TryGetValue(register, out int previous); observable[register] = previous | mask;
            }
            return Analyze(vertex, semantic, semanticIndex, observable, out deadOutputs);
        }

        private static bool Analyze(Program vertex, string semantic, int semanticIndex,
            IReadOnlyDictionary<uint, int> observable, out object[] deadOutputs)
        {
            deadOutputs = Array.Empty<object>();
            SignatureElement selectedInput = null;
            foreach (var input in vertex.Inputs)
            {
                if (!Same(input, semantic, semanticIndex)) continue;
                if (selectedInput != null || checked((int)input.SystemValue) != 0) return false;
                selectedInput = input;
            }
            if (selectedInput == null) return false;
            uint inputRegister = selectedInput.Register; int inputMask = selectedInput.Mask;
            var declaredInputs = vertex.DeclaredInputs;
            var taint = new Dictionary<uint, int>(); var defined = new Dictionary<uint, int>();
            var outputsTaint = new Dictionary<uint, int>();
            var instructions = vertex.Instructions;
            if (instructions.Length == 0 || Array.FindIndex(instructions, instruction => instruction.Opcode == Ret) != instructions.Length - 1) return false;
            for (int at = 0; at < instructions.Length - 1; at++)
            {
                var instruction = instructions[at];
                int opcode = instruction.Opcode;
                if (!Elementwise(opcode) && opcode != 15 && opcode != 16 && opcode != 17) return false;
                var operands = instruction.Operands; if (operands.Length < 2) return false;
                var destination = operands[0]; int kind = destination.Kind;
                var indices = destination.Indices;
                if ((kind != Temp && kind != Output) || indices.Length != 1 || indices[0].Relative != null
                    || destination.Selection != 0) return false;
                uint register = indices[0].Immediate; int written = destination.Components;
                if (written <= 0 || written > 15) return false;
                int dependent = 0;
                for (int lane = 0; lane < 4; lane++)
                {
                    if ((written & 1 << lane) == 0) continue;
                    for (int source = 1; source < operands.Length; source++)
                    {
                        int first = opcode >= 15 && opcode <= 17 ? 0 : lane;
                        int count = opcode >= 15 && opcode <= 17 ? opcode - 13 : 1;
                        for (int component = first; component < first + count; component++)
                        {
                            if (!Depends(operands[source], component, out bool value)) return false;
                            if (value) dependent |= 1 << lane;
                        }
                    }
                }
                var state = kind == Temp ? taint : outputsTaint; state.TryGetValue(register, out int previous);
                state[register] = previous & ~written | dependent;
                if (kind == Temp) { defined.TryGetValue(register, out int prior); defined[register] = prior | written; }
            }
            // Final output state, including overwrites, decides observability. An
            // intermediate write to an output is not a draw until the sole RET.
            var dead = new List<object>();
            foreach (var output in vertex.Outputs)
            {
                uint register = output.Register; outputsTaint.TryGetValue(register, out int lanes);
                lanes &= output.Mask; observable.TryGetValue(register, out int used);
                if ((lanes & used) != 0) return false;
                if (lanes != 0) dead.Add(new Dictionary<string, object>
                { ["Semantic"] = output.Name, ["SemanticIndex"] = checked((int)output.SemanticIndex),
                    ["VertexRegister"] = register, ["DependentMask"] = lanes, ["ObservableMask"] = used });
            }
            // Every tainted lane must belong to a declared output component.
            var declaredOutputs = vertex.DeclaredOutputs;
            foreach (var pair in outputsTaint)
            {
                declaredOutputs.TryGetValue(pair.Key, out int mask);
                if ((pair.Value & ~mask) != 0) return false;
            }
            deadOutputs = dead.ToArray(); return true;

            bool Depends(Operand source, int lane, out bool dependent)
            {
                dependent = false; int sourceKind = source.Kind; var sourceIndices = source.Indices;
                foreach (var sourceIndex in sourceIndices)
                    if (sourceIndex.Relative is Operand relative)
                    {
                        // Eye-indexed constant buffers are unrelated to this candidate.
                        // A candidate-dependent address could select arbitrary words.
                        if (!Depends(relative, 0, out bool address) || address) return false;
                    }
                if (sourceKind == Immediate32 || sourceKind == Cb || sourceKind == ImmediateCb) return true;
                if ((sourceKind != Temp && sourceKind != Input) || sourceIndices.Length != 1 || sourceIndices[0].Relative != null) return false;
                if (!Lane(source, lane, out int component)) return false;
                uint sourceRegister = sourceIndices[0].Immediate;
                if (sourceKind == Input)
                {
                    declaredInputs.TryGetValue(sourceRegister, out int declared);
                    if ((declared & 1 << component) == 0) return false;
                    dependent = sourceRegister == inputRegister && (inputMask & 1 << component) != 0;
                }
                else
                {
                    defined.TryGetValue(sourceRegister, out int written);
                    if ((written & 1 << component) == 0) return false;
                    taint.TryGetValue(sourceRegister, out int mask); dependent = (mask & 1 << component) != 0;
                }
                return true;
            }
        }

        private static bool CollectInputReads(Instruction[] instructions, Dictionary<uint, int> masks)
        {
            // Every branch is scanned. This is a conservative input-read superset;
            // fragment control flow cannot expose an input component never read.
            foreach (var instruction in instructions)
            foreach (var operand in instruction.Operands)
                if (!CollectOperand(operand)) return false;
            return true;

            bool CollectOperand(Operand operand)
            {
                var indices = operand.Indices;
                if (operand.Kind == Input)
                {
                    // An unknown register invalidates the complete scan. A bad lane
                    // selector invalidates only its known register.
                    if (indices.Length != 1 || indices[0].Relative != null) return false;
                    uint register = indices[0].Immediate;
                    masks.TryGetValue(register, out int mask);
                    if (mask >= 0)
                    {
                        for (int lane = 0; lane < 4; lane++)
                        {
                            if (!Lane(operand, lane, out int component)) { mask = -1; break; }
                            mask |= 1 << component;
                        }
                        masks[register] = mask;
                    }
                }
                foreach (var index in indices)
                    if (index.Relative != null && !CollectOperand(index.Relative)) return false;
                return true;
            }
        }
        private static bool MapLanes(int outputMask, int inputMask, int readMask, out int mapped)
        {
            mapped = 0;
            if ((readMask & ~inputMask) != 0) return false;
            int outputLane = 0;
            for (int inputLane = 0; inputLane < 4; inputLane++)
            {
                int inputBit = 1 << inputLane;
                if ((inputMask & inputBit) == 0) continue;
                while (outputLane < 4 && (outputMask & 1 << outputLane) == 0) outputLane++;
                if ((readMask & inputBit) != 0)
                {
                    if (outputLane == 4) return false;
                    mapped |= 1 << outputLane;
                }
                if (outputLane < 4) outputLane++;
            }
            return true;
        }
        private static bool Lane(Operand operand, int destinationLane, out int sourceLane)
        {
            int selection = operand.Selection, components = operand.Components;
            sourceLane = selection == 1 ? components >> (destinationLane * 2) & 3 : selection == 2 ? components : -1;
            return sourceLane >= 0 && sourceLane < 4;
        }
        private static bool Target(int target, out string semantic, out int index)
        {
            index = 0; semantic = target == 0 ? "POSITION" : target == 1 ? "NORMAL" : target == 2 ? "TANGENT" : target == 3 ? "COLOR" : null;
            if (target >= 5 && target <= 12) { semantic = "TEXCOORD"; index = target - 5; }
            return semantic != null;
        }
        private static IEnumerable<AssetTypeValueField> Channels(AssetTypeValueField record)
            => PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(record, "m_Channels"), "m_Channels");
        private static bool UniqueSemantics(SignatureElement[] elements)
        {
            var seen = new HashSet<(string, int)>();
            foreach (var element in elements)
                if (!seen.Add((element.Name.ToUpperInvariant(), checked((int)element.SemanticIndex)))) return false;
            return true;
        }
        private static bool Same(SignatureElement value, string name, int index) => string.Equals(value.Name, name, StringComparison.OrdinalIgnoreCase)
            && checked((int)value.SemanticIndex) == index;
        private static Dictionary<uint, int> SignatureMasks(SignatureElement[] elements)
        {
            var masks = new Dictionary<uint, int>();
            foreach (var element in elements)
            {
                masks.TryGetValue(element.Register, out int mask);
                masks[element.Register] = mask | element.Mask;
            }
            return masks;
        }
        private static bool Elementwise(int opcode) => opcode == 0 || opcode == 1 || opcode == 14 || opcode == 24 || opcode == 25 || opcode == 26 || opcode == 27
            || opcode == 29 || opcode == 30 || opcode == 32 || opcode == 34 || opcode == 39 || opcode == 40 || opcode == 41 || opcode == 42 || opcode == 43
            || opcode == 49 || opcode == 50 || opcode == 51 || opcode == 52 || opcode == 54 || opcode == 55 || opcode == 56 || opcode == 57 || opcode == 59
            || opcode == 64 || opcode == 65 || opcode == 66 || opcode == 67 || opcode == 68 || opcode == 75 || opcode == 79 || opcode == 80 || opcode == 84 || opcode == 85 || opcode == 87;
        private static Program Decode(byte[] dxbc)
        {
            var sections = DecodeCore(() => ParseContainer(dxbc));
            var code = sections.Single(section => section.Tag == "SHDR" || section.Tag == "SHEX");
            var shader = DecodeCore(() => DecodeShader(code.Data));
            SignatureElement[] Signature(string tag)
            {
                var section = sections.Single(value => value.Tag == tag);
                return DecodeCore(() => DecodeSignature(section.Data));
            }
            using (var hash = SHA256.Create())
                return new Program { Hash = string.Concat(hash.ComputeHash(dxbc).Select(value => value.ToString("x2"))),
                    Instructions = shader.Instructions.Where(instruction => !IsDeclaration(instruction.Opcode)).ToArray(),
                    Inputs = Signature("ISGN"), Outputs = Signature("OSGN") };
        }
        private static int Number(AssetTypeValueField value, string name) => PreviewMonoShaderContract.Number(value, name);
        private static T DecodeCore<T>(Func<T> decode)
        {
            try { return decode(); }
            catch (Exception error) when (error is not OutOfMemoryException && error is not AccessViolationException)
            { throw new InvalidDataException("Compiled vertex-input liveness proof failed: " + error.Message, error); }
        }
    }
}
