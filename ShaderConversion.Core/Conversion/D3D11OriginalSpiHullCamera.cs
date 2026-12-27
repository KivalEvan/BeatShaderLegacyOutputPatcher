using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;
using static ShaderConversion.Core.DxbcTessellationFormat;

namespace ShaderConversion.Core
{
    /// <summary>Paired native-field correction for original implicit-passthrough Hull first-eye reads.</summary>
    /// <remarks>Only exact MONO/SPI instruction correspondence and complete role-proved fields are accepted. The caller
    /// must validate the entire generated pipeline, including the physical carrier from VS, consistent patch instance,
    /// every phase/CP/patch link and native camera services. This helper supplies no native values or admission.</remarks>
    public static class D3D11OriginalSpiHullCamera
    {
        /// <summary>Detects direct camera reads for qualification routing only; true grants no source or native proof.</summary>
        /// <param name="program">Exact original Hull bytes.</param>
        /// <param name="register">Metadata-authenticated original paired camera register.</param>
        /// <returns>True if a nondeclaration directly reads that original paired group.</returns>
        /// <exception cref="ArgumentNullException">Program is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Register is outside the constant-buffer range.</exception>
        public static bool HasStaticCameraRead(byte[] program, int register)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (register < 0 || register >= 15) throw new ArgumentOutOfRangeException(nameof(register));
            return DxbcOriginalPipelineFormat.Parse((byte[])program.Clone(), 3).Shader.Instructions
                .Where(i => !DxbcOriginalPipelineFormat.IsDeclaration(i.Opcode)).SelectMany(i => i.Operands)
                .Any(o => o.Kind == Cb && o.Indices[0].Immediate == register && o.Indices.All(v => v.Relative == null));
        }

        /// <summary>Indexes original first-eye Hull fields with parity from the original physical control-point carrier.</summary>
        /// <param name="mono">Exact retained original MONO Hull bytes.</param>
        /// <param name="stereo">Exact retained original SPI Hull bytes.</param>
        /// <param name="fields">Complete original native-field correspondence. Its stage-zero plans describe metadata only; no pixel proof is used.</param>
        /// <returns>A caller-owned compatibility derivative or typed rejection; every source input remains unchanged.</returns>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        public static StageConversionResult Convert(byte[] mono, byte[] stereo, OriginalStaticFirstEyePlan fields)
        {
            if (mono == null || stereo == null || fields == null) throw new ArgumentNullException();
            try
            {
                Require(fields.Mono.Stage == 0 && fields.Stereo.Stage == 0, "Hull camera correspondence requires resource-only field plans");
                var m = DxbcOriginalPipelineFormat.Parse((byte[])mono.Clone(), 3);
                var s = DxbcOriginalPipelineFormat.Parse((byte[])stereo.Clone(), 3);
                Require(m.Shader.Version == s.Shader.Version && s.Shader.Instructions[0].Opcode == 113
                    && !s.Shader.Instructions.Any(i => i.Opcode == 114), "Paired Hull camera requires matching implicit-passthrough SM5 stages");
                bool Same(SignatureElement a, SignatureElement b) => a.Name == b.Name && a.SemanticIndex == b.SemanticIndex
                    && a.SystemValue == b.SystemValue && a.ComponentType == b.ComponentType && a.Register == b.Register
                    && a.Mask == b.Mask && a.UsedMask == b.UsedMask;
                bool Carrier(SignatureElement a) => a.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)
                    && a.SystemValue == 0 && a.ComponentType == 1 && a.SemanticIndex == 0 && a.Mask == 1;
                var carriers = s.Inputs.Where(Carrier).ToArray();
                Require(carriers.Length == 1 && carriers[0].UsedMask == 1 && carriers[0].Register < 32
                    && s.Outputs.Count(Carrier) == 1 && s.Outputs.Single(Carrier).Register == carriers[0].Register,
                    "Paired Hull camera lacks its exact implicit physical carrier");
                foreach (var pair in new[] { Tuple.Create(m.Inputs, s.Inputs), Tuple.Create(m.Outputs, s.Outputs) })
                {
                    var retained = pair.Item2.Where(e => !Carrier(e)).ToArray();
                    Require(pair.Item1.Length == retained.Length && pair.Item1.Zip(retained, Same).All(v => v)
                        && !pair.Item1.Any(Carrier), "Paired Hull interfaces differ outside the original physical carrier");
                }
                Require(m.Patch.Length == s.Patch.Length && m.Patch.Zip(s.Patch, Same).All(v => v), "Paired Hull patch interfaces differ");
                var mc = m.Sections.Single(v => v.Tag == "SHEX"); var sc = s.Sections.Single(v => v.Tag == "SHEX");
                Require(m.Sections.Where(v => v != mc && v.Tag != "ISGN" && v.Tag != "OSGN").Select(v => v.Tag)
                    .SequenceEqual(s.Sections.Where(v => v != sc && v.Tag != "ISGN" && v.Tag != "OSGN").Select(v => v.Tag))
                    && m.Sections.Where(v => v != mc && v.Tag != "ISGN" && v.Tag != "OSGN")
                        .Zip(s.Sections.Where(v => v != sc && v.Tag != "ISGN" && v.Tag != "OSGN"), (a, b) => a.Data.SequenceEqual(b.Data)).All(v => v),
                    "Paired Hull opaque/patch metadata differs");
                var aCode = m.Shader.Instructions.Where(i => i.Opcode != DclCb).ToArray();
                var bCode = s.Shader.Instructions.Where(i => i.Opcode != DclCb).ToArray();
                Require(aCode.Length == bCode.Length, "Paired Hull instruction counts differ");
                var cameraReads = new Dictionary<int, OriginalStaticFirstEyeField[]>();
                for (int n = 0; n < aCode.Length; n++)
                {
                    var a = aCode[n]; var b = bCode[n]; var expected = (uint[])a.Words.Clone();
                    Require(a.Operands.Where(o => o.Kind == Cb).Concat(b.Operands.Where(o => o.Kind == Cb))
                        .All(o => o.Indices.Length == 2 && o.Indices.All(i => i.Relative == null)), "Paired Hull has relative original camera addresses");
                    if (!DxbcOriginalPipelineFormat.IsDeclaration(a.Opcode))
                    foreach (var operand in a.Operands.Where(o => o.Kind == Cb))
                    {
                        int mask = D3D11OriginalSpiPipelineSource.ReadMask(a, System.Array.IndexOf(a.Operands, operand), fields.Mono.Textures);
                        var matches = fields.Fields.Where(f => f.MonoRegister == operand.Indices[0].Immediate
                            && operand.Indices[1].Immediate >= f.MonoRow && operand.Indices[1].Immediate < f.MonoRow + f.Rows && (mask & f.Mask) != 0).ToArray();
                        Require(matches.Length > 0 && (mask & ~matches.Aggregate(0, (value, field) => value | field.Mask)) == 0,
                            "Paired Hull native read lacks complete consumed-field associations");
                        var addresses = matches.Select(f => Tuple.Create(f.StereoRegister, f.StereoRow + operand.Indices[1].Immediate - f.MonoRow)).Distinct().ToArray();
                        Require(addresses.Length == 1, "Paired Hull packed native read maps its consumed fields to different addresses");
                        expected[operand.Indices[0].WordOffset] = (uint)addresses[0].Item1;
                        expected[operand.Indices[1].WordOffset] = (uint)addresses[0].Item2;
                    }
                    Require(expected.SequenceEqual(b.Words), "Paired Hull source words differ outside exact native field addresses");
                    var reads = b.Operands.Where(o => o.Kind == Cb).Select(o => fields.Fields.SingleOrDefault(f => f.EyeStrideRows != 0
                        && f.StereoRegister == o.Indices[0].Immediate && o.Indices[1].Immediate >= f.StereoRow
                        && o.Indices[1].Immediate < f.StereoRow + f.Rows)).Where(f => f != null).ToArray();
                    if (reads.Length != 0) cameraReads.Add(b.Offset, reads);
                }
                Require(cameraReads.Count > 0, "Paired Hull contains no first-eye native read to correct");
                var output = new List<Instruction>(); var changed = new HashSet<int>(); int inserted = 0;
                var original = s.Shader.Instructions; int firstPhase = Array.FindIndex(original, i => i.Opcode == 115 || i.Opcode == 116);
                Require(firstPhase > 0, "Paired Hull has no fork/join phases");
                foreach (var i in original.Take(firstPhase))
                {
                    if (i.Opcode == DclCb && i.Operands[0].Indices[0].Immediate == fields.Stereo.StereoBuffer)
                    {
                        var words = (uint[])i.Words.Clone(); words[0] |= 0x800u;
                        words[i.Operands[0].Indices[1].WordOffset] = Math.Max(i.Operands[0].Indices[1].Immediate,
                            (uint)fields.Fields.Where(f => f.EyeStrideRows != 0).Max(f => f.StereoRow + f.Rows + f.EyeStrideRows));
                        output.Add(Decode(words)); changed.Add(i.Offset);
                    }
                    else output.Add(i);
                }
                for (int start = firstPhase; start < original.Length;)
                {
                    int end = start + 1; while (end < original.Length && original[end].Opcode != 115 && original[end].Opcode != 116) end++;
                    var phase = original.Skip(start).Take(end - start).ToArray(); output.Add(phase[0]);
                    if (!phase.Any(i => cameraReads.ContainsKey(i.Offset))) { output.AddRange(phase.Skip(1)); start = end; continue; }
                    var temps = phase.Where(i => i.Opcode == DclTemps).ToArray();
                    Require(temps.Length == 1 && temps[0].Suffix[0] < 4096, "Paired Hull phase needs one bounded original temporary declaration");
                    uint eye = temps[0].Suffix[0]; bool matrix = phase.Any(i => cameraReads.TryGetValue(i.Offset, out var maps) && maps.Any(f => f.EyeStrideRows == 4));
                    Require(!matrix || eye < 4095, "Paired Hull matrix temporary exceeds its bound");
                    int executable = Array.FindIndex(phase, 1, i => !DxbcOriginalPipelineFormat.IsDeclaration(i.Opcode));
                    Require(executable > 0, "Paired Hull phase has no executable body");
                    var declarations = phase.Take(executable).Where(i => i.Opcode == DclInput && i.Operands[0].Kind == ControlPoint
                        && i.Operands[0].Indices.Last().Immediate == carriers[0].Register).ToArray();
                    Require(declarations.Length == 0 || declarations.Length == 1 && declarations[0].Operands[0].Words
                        .SequenceEqual(new[] { 0x219012u, 3u, carriers[0].Register }), "Paired Hull physical carrier declaration differs");
                    foreach (var i in phase.Skip(1).Take(executable - 1))
                    {
                        if (i.Opcode == DclTemps) { var words = (uint[])i.Words.Clone(); words[1] += matrix ? 2u : 1u; output.Add(Decode(words)); changed.Add(i.Offset); }
                        else output.Add(i);
                    }
                    if (declarations.Length == 0) { output.Add(Decode(new[] { 0x0400005fu, 0x219012u, 3u, carriers[0].Register })); inserted++; }
                    output.Add(Decode(new[] { 0x08000001u, 0x100012u, eye, 0x21900au, 0u, carriers[0].Register, 0x4001u, 1u })); inserted++;
                    if (matrix) { output.Add(Decode(new[] { 0x07000029u, 0x100012u, eye + 1, 0x10000au, eye, 0x4001u, 2u })); inserted++; }
                    foreach (var i in phase.Skip(executable))
                    {
                        if (!cameraReads.ContainsKey(i.Offset)) { output.Add(i); continue; }
                        var words = DxbcSampleExtensions.CopyPrefix(i.Words, i);
                        foreach (var operand in i.Operands)
                        {
                            var field = operand.Kind == Cb ? fields.Fields.SingleOrDefault(f => f.EyeStrideRows != 0 && f.StereoRegister == operand.Indices[0].Immediate
                                && operand.Indices[1].Immediate >= f.StereoRow && operand.Indices[1].Immediate < f.StereoRow + f.Rows) : null;
                            words.AddRange(field == null ? operand.Words : operand.Words.Take(1).Select(v => v & ~(7u << 25) | 3u << 25)
                                .Concat(operand.Words.Skip(1)).Concat(new[] { 0x10000au, field.EyeStrideRows == 4 ? eye + 1 : eye }));
                        }
                        words.AddRange(i.Suffix); words[0] = words[0] & 0x80ffffffu | (uint)words.Count << 24;
                        output.Add(Decode(words.ToArray())); changed.Add(i.Offset);
                    }
                    start = end;
                }
                var stream = new List<uint> { s.Shader.Version, 0 }; foreach (var i in output) stream.AddRange(i.Words); stream[1] = (uint)stream.Count;
                var data = new byte[stream.Count * 4]; for (int n = 0; n < stream.Count; n++) WriteUInt32(data, n * 4, stream[n]);
                var bytes = SerializeContainer(s.Sections.Select(v => v == sc ? new Section(v.Tag, data) : v).ToArray());
                DxbcOriginalPipelineFormat.Parse(bytes, 3);
                return new StageConversionResult(bytes, new StageConversionReport { VersionToken = s.Shader.Version, Stage = "Hull", StereoInstancing = true,
                    OriginalInstructionCount = original.Length, UnchangedOriginalInstructionCount = original.Length - changed.Count,
                    ChangedOriginalInstructionOffsets = Array.AsReadOnly(changed.OrderBy(v => v).ToArray()), InsertedInstructionCount = inserted,
                    EyeInputRegister = (int)carriers[0].Register, EyeOutputRegister = -1 }, new string[0]);
            }
            catch (UnsupportedProgramException e) { return new StageConversionResult(null, null, new[] { e.Message }, e.Kind); }
        }
        private static Instruction Decode(uint[] words) => DxbcTessellationFormat.DecodeInstructionForOriginalPipeline(words);
    }
}
