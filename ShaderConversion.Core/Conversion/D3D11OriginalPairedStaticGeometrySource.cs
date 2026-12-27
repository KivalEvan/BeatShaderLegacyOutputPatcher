using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Qualifies paired static MONO/SPI VS/GS/PS sources before adding same-eye geometry routing.</summary>
    /// <remarks>Original programs and native layouts are retained. The caller authenticates complete source envelopes,
    /// native field roles, selectors and pass ownership. Generated copies require paired physical instances P=2*V+E,
    /// identical non-eye source values, original primitive/state/viewport services and geometry support. No native values
    /// or runtime admission are supplied; this does not relax qualification of genuine original SPI stages.</remarks>
    public static class D3D11OriginalPairedStaticGeometrySource
    {
        /// <summary>Checks complete original pairs and returns a validated generated three-stage compatibility chain.</summary>
        /// <param name="mono">Exact original MONO stages in VS/GS/PS order; copied and not retained.</param>
        /// <param name="stereo">Their exact static SPI-selector peers in the same order.</param>
        /// <param name="monoPlans">Complete original MONO native metadata.</param>
        /// <param name="stereoPlans">Complete original SPI-selector native metadata.</param>
        /// <param name="geometryFields">Complete disjoint native role/address associations for the geometry pair.</param>
        /// <param name="stages">Caller-owned compatibility stages on success; null on rejection.</param>
        /// <returns>Conditional compiled-link evidence, never draw or native admission.</returns>
        /// <exception cref="ArgumentNullException">A required input or element is null.</exception>
        public static ProgramValidationResult Convert(IReadOnlyList<byte[]> mono, IReadOnlyList<byte[]> stereo,
            IReadOnlyList<OriginalSpiPipelineStagePlan> monoPlans, IReadOnlyList<OriginalSpiPipelineStagePlan> stereoPlans,
            IEnumerable<OriginalStaticFirstEyeField> geometryFields, out IReadOnlyList<StageConversionResult> stages)
            => ConvertCore(mono, stereo, monoPlans, stereoPlans, geometryFields, false, out stages);

        // Complete source callers retain the authored limit and receive an explicit invocation counter.
        // The public route deliberately keeps its stricter historical emission analysis.
        internal static ProgramValidationResult ConvertWithDeclaredLimit(IReadOnlyList<byte[]> mono, IReadOnlyList<byte[]> stereo,
            IReadOnlyList<OriginalSpiPipelineStagePlan> monoPlans, IReadOnlyList<OriginalSpiPipelineStagePlan> stereoPlans,
            IEnumerable<OriginalStaticFirstEyeField> geometryFields, out IReadOnlyList<StageConversionResult> stages)
            => ConvertCore(mono, stereo, monoPlans, stereoPlans, geometryFields, true, out stages);

        internal static ProgramValidationResult ValidateDeclaredLimitLink(IReadOnlyList<byte[]> programs,
            IReadOnlyList<OriginalSpiPipelineStagePlan> plans, out IReadOnlyList<StageConversionReport> reports)
        {
            var proof = D3D11OriginalSpiPipelineSource.ValidateOriginalSourceControlLink(programs, plans, out reports, out var control);
            if (!proof.Success) return proof;
            if (!plans.Select(p => p.Stage).SequenceEqual(new[] { 1, 2, 0 }) || control.UniformExits.Count != 0)
            {
                reports = null;
                return new ProgramValidationResult(ProgramRejectionKind.Unsupported,
                    new[] { "Paired static declared-limit proof requires a complete chain without conditional routing exemptions" });
            }
            return proof;
        }

        private static ProgramValidationResult ConvertCore(IReadOnlyList<byte[]> mono, IReadOnlyList<byte[]> stereo,
            IReadOnlyList<OriginalSpiPipelineStagePlan> monoPlans, IReadOnlyList<OriginalSpiPipelineStagePlan> stereoPlans,
            IEnumerable<OriginalStaticFirstEyeField> geometryFields, bool declaredLimit, out IReadOnlyList<StageConversionResult> stages)
        {
            stages = null;
            if (mono == null || stereo == null || monoPlans == null || stereoPlans == null || geometryFields == null
                || mono.Any(p => p == null) || stereo.Any(p => p == null) || monoPlans.Any(p => p == null) || stereoPlans.Any(p => p == null))
                throw new ArgumentNullException();
            try
            {
                int[] chain = { 1, 2, 0 };
                Require(mono.Count == 3 && stereo.Count == 3 && monoPlans.Count == 3 && stereoPlans.Count == 3
                    && monoPlans.Select(p => p.Stage).SequenceEqual(chain) && stereoPlans.Select(p => p.Stage).SequenceEqual(chain)
                    && monoPlans.All(p => !p.Stereo) && stereoPlans.All(p => p.Stereo), "Paired static geometry requires complete MONO/SPI VS/GS/PS chains");
                Require(monoPlans.Concat(stereoPlans).All(p => !p.BaseBuffer.HasValue && !p.StructuredBufferRegister.HasValue
                    && p.Buffers.All(b => b.ElementStrideRows == 0)), "Paired static geometry excludes original instance mechanisms");
                IReadOnlyList<StageConversionReport> originalReports;
                var original = declaredLimit ? ValidateDeclaredLimitLink(mono, monoPlans, out originalReports)
                    : D3D11OriginalSpiPipelineSource.ValidateLink(mono, monoPlans, out originalReports);
                Require(original.Success, "Paired static geometry original MONO chain: " + string.Join("; ", original.Diagnostics));
                var a = mono.Select((p, i) => DxbcOriginalPipelineFormat.Parse((byte[])p.Clone(), chain[i])).ToArray();
                var b = stereo.Select((p, i) => DxbcOriginalPipelineFormat.Parse((byte[])p.Clone(), chain[i])).ToArray();
                foreach (var program in a.Concat(b))
                    Require(!program.Inputs.Concat(program.Outputs).Any(s => s.SystemValue == InstanceId || s.SystemValue == RenderTargetArrayIndex
                        || s.SystemValue == 5 || s.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase))
                        && !program.Shader.Instructions.Any(i => i.Opcode == 105), "Paired static geometry source has an existing carrier, layer, viewport or indexable temporary");
                foreach (int i in new[] { 0, 2 })
                    Require(mono[i].SequenceEqual(stereo[i]) && SameBindings(monoPlans[i], stereoPlans[i])
                        && !monoPlans[i].StereoBuffer.HasValue && !stereoPlans[i].StereoBuffer.HasValue,
                        "Paired static geometry vertex/pixel source or complete native layout differs");
                var fields = geometryFields.ToArray();
                // These stage-zero plans validate resource/field occupancy only, as in the Hull camera pair.
                // The actual geometry programs are parsed and linked exclusively as stage two.
                OriginalStaticFirstEyePlan map;
                try { map = new OriginalStaticFirstEyePlan(Native(monoPlans[1]), Native(stereoPlans[1]), fields); }
                catch (ArgumentException e) { throw new UnsupportedProgramException("Paired static geometry field coverage: " + e.Message); }
                var camera = fields.Where(f => f.EyeStrideRows != 0).ToArray();
                Require(camera.Length == 1 && camera[0].StereoRegister == stereoPlans[1].StereoBuffer
                    && camera[0].StereoRow == 24 && camera[0].Rows == 4 && camera[0].Mask == 15 && camera[0].EyeStrideRows == 4,
                    "Paired static geometry requires only its complete original paired VP field");
                CompareGeometry(a[1], b[1], monoPlans[1], stereoPlans[1], map.Fields);
                uint semantic = Enumerable.Range(0, 32).Select(i => (uint)i).FirstOrDefault(i => !a.Concat(b)
                    .SelectMany(p => p.Inputs.Concat(p.Outputs)).Any(s => s.Name.Equals("ASSET_PIPELINE_EYE" + i, StringComparison.OrdinalIgnoreCase)));
                Require(!a.Concat(b).SelectMany(p => p.Inputs.Concat(p.Outputs)).Any(s => s.Name.Equals("ASSET_PIPELINE_EYE" + semantic, StringComparison.OrdinalIgnoreCase)), "No free paired-static eye semantic");
                var vertex = Vertex(b[0], semantic);
                var geometry = Geometry(b[1], stereoPlans[1], map.Fields, semantic, declaredLimit);
                var generated = new[] { vertex.Program, geometry.Program, (byte[])stereo[2].Clone() };
                IReadOnlyList<StageConversionReport> reports;
                var linked = declaredLimit ? ValidateDeclaredLimitLink(generated, stereoPlans, out reports)
                    : D3D11OriginalSpiPipelineSource.ValidateLink(generated, stereoPlans, out reports);
                Require(linked.Success, "Paired static geometry generated complete link: " + string.Join("; ", linked.Diagnostics));
                if (declaredLimit)
                {
                    var termination = ValidateExplicitDeclaredLimitTermination(stereo[1], geometry.Program);
                    Require(termination.Success, "Paired static geometry explicit invocation termination: " + string.Join("; ", termination.Diagnostics));
                }
                vertex.Report.OriginalInputs = originalReports[0].OriginalInputs;
                geometry.Report.OriginalInputs = originalReports[1].OriginalInputs;
                stages = Array.AsReadOnly(new[] { vertex, geometry, new StageConversionResult(generated[2], reports[2], new string[0]) });
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException e) { return new ProgramValidationResult(e.Kind, new[] { e.Message }); }
        }

        // This proves the generated counter independently of the declared-limit execution proof,
        // which ends its own analysis at the Nth EMIT. Complete source/body identity is replayed by the caller.
        internal static ProgramValidationResult ValidateExplicitDeclaredLimitTermination(byte[] original, byte[] generated)
        {
            try
            {
                var source = DxbcOriginalPipelineFormat.Parse(original, 2);
                var target = DxbcOriginalPipelineFormat.Parse(generated, 2);
                var sourceTemps = source.Shader.Instructions.SingleOrDefault(i => i.Opcode == DclTemps);
                uint first = sourceTemps == null ? 0 : sourceTemps.Suffix[0], count = first + 2, condition = first + 3;
                Require(first <= 4092 && target.Shader.Instructions.Single(i => i.Opcode == DclTemps).Suffix[0] == first + 4,
                    "Explicit GS invocation counter lacks fresh declared temporaries");
                uint maximum = source.Shader.Instructions.Single(i => i.Opcode == 94).Suffix[0];
                Require(maximum > 0 && target.Shader.Instructions.Single(i => i.Opcode == 94).Suffix[0] == maximum
                    && source.OutputStream == 0 && target.OutputStream == 0,
                    "Explicit GS invocation counter changed the authored limit or output stream");
                var body = target.Shader.Instructions.Where(i => !DxbcOriginalPipelineFormat.IsDeclaration(i.Opcode)).ToArray();
                DxbcStructuredControlFlow.Create(new Shader { Version = target.Shader.Version, Instructions = body });
                var owned = new HashSet<int>();
                Require(body.Length >= 3 && body[0].Opcode == And && body[1].Opcode == Ishl
                    && body[2].Words.SequenceEqual(NewInstruction(Mov, new[] { Register(Temp, count, true), new uint[] { 0x4001u, 0u } }).Words),
                    "Explicit GS invocation counter is not initialized before original control flow");
                owned.Add(2);
                int emissions = 0;
                for (int at = 0; at < body.Length; at++)
                {
                    int opcode = body[at].Opcode;
                    if (opcode != 19 && opcode != 117 && opcode != 119) continue;
                    Require(at + 3 < body.Length
                        && body[at + 1].Words.SequenceEqual(NewInstruction(30, new[] { Register(Temp, count, true), Register(Temp, count, false), new uint[] { 0x4001u, 1u } }).Words)
                        && body[at + 2].Words.SequenceEqual(NewInstruction(Ieq, new[] { Register(Temp, condition, true), Register(Temp, count, false), new uint[] { 0x4001u, maximum } }).Words)
                        && body[at + 3].Words.SequenceEqual(ConditionalReturn(condition).Words),
                        "Explicit GS invocation limit must return immediately after its Nth emitted vertex");
                    owned.Add(at + 1); owned.Add(at + 2); owned.Add(at + 3); emissions++;
                }
                Require(emissions > 0, "Explicit GS invocation limit has no stream-zero emission");
                for (int at = 0; at < body.Length; at++)
                    Require(owned.Contains(at) || !body[at].Operands.SelectMany(o => o.Walk()).Any(o => o.Kind == Temp
                        && o.Indices.Length == 1 && o.Indices[0].Immediate >= count),
                        "Explicit GS invocation counter is observed or changed outside its owned guard");
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException e) { return new ProgramValidationResult(e.Kind, new[] { e.Message }); }
        }

        private static Instruction ConditionalReturn(uint condition)
            => DxbcOriginalPipelineFormat.DecodeInstruction(new[] { 3u << 24 | 0x40000u | 63u, Register(Temp, condition, false)[0], condition }, 2);

        private static Original2021StagePlan Native(OriginalSpiPipelineStagePlan p)
            => new Original2021StagePlan(0, p.Stereo, p.Buffers, p.Textures, p.Samplers, p.StereoBuffer, p.StereoBanks, p.BaseBuffer);

        private static bool SameBindings(OriginalSpiPipelineStagePlan a, OriginalSpiPipelineStagePlan b)
            => a.Buffers.Count == b.Buffers.Count && a.Buffers.Zip(b.Buffers, (x, y) => x.Register == y.Register && x.Rows == y.Rows
                && x.PreserveOriginalView == y.PreserveOriginalView && x.ReadableMasks.SequenceEqual(y.ReadableMasks)).All(v => v)
                && a.Textures.Select(t => Tuple.Create(t.Register, t.Dimension)).SequenceEqual(b.Textures.Select(t => Tuple.Create(t.Register, t.Dimension)))
                && a.Samplers.SequenceEqual(b.Samplers);

        private static void CompareGeometry(DxbcOriginalPipelineFormat.Decoded a, DxbcOriginalPipelineFormat.Decoded b,
            OriginalSpiPipelineStagePlan mono, OriginalSpiPipelineStagePlan stereo, IReadOnlyList<OriginalStaticFirstEyeField> fields)
        {
            Require(a.Shader.Version == b.Shader.Version && a.Sections.Where(s => s.Tag != "SHEX" && s.Tag != "SHDR").Select(s => s.Tag)
                .SequenceEqual(b.Sections.Where(s => s.Tag != "SHEX" && s.Tag != "SHDR").Select(s => s.Tag))
                && a.Sections.Where(s => s.Tag != "SHEX" && s.Tag != "SHDR").Zip(b.Sections.Where(s => s.Tag != "SHEX" && s.Tag != "SHDR"),
                    (x, y) => x.Data.SequenceEqual(y.Data)).All(v => v), "Paired static geometry signatures or opaque chunks differ");
            foreach (var pair in new[] { Tuple.Create(a, mono), Tuple.Create(b, stereo) })
            foreach (var i in pair.Item1.Shader.Instructions.Where(i => i.Opcode == DclCb))
            {
                var o = i.Operands.Single();
                Require(o.Kind == Cb && o.Indices.Length == 2 && o.Indices.All(n => n.Relative == null)
                    && (i.Words[0] & 0x800u) == 0 && pair.Item2.Buffers.Any(buffer => buffer.Register == o.Indices[0].Immediate
                        && o.Indices[1].Immediate > 0 && o.Indices[1].Immediate <= buffer.Rows), "Paired static geometry source CB declaration differs from complete metadata");
            }
            var left = a.Shader.Instructions.Where(i => i.Opcode != DclCb).ToArray();
            var right = b.Shader.Instructions.Where(i => i.Opcode != DclCb).ToArray();
            Require(left.Length == right.Length, "Paired static geometry instruction counts differ");
            for (int n = 0; n < left.Length; n++)
            {
                var i = left[n]; var expected = (uint[])i.Words.Clone();
                if (!DxbcOriginalPipelineFormat.IsDeclaration(i.Opcode))
                foreach (var operand in i.Operands.Where(o => o.Kind == Cb))
                {
                    Require(operand.Indices.Length == 2 && operand.Indices.All(x => x.Relative == null), "Paired static geometry native addresses must be direct");
                    int mask = D3D11OriginalSpiPipelineSource.ReadMask(i, Array.IndexOf(i.Operands, operand), mono.Textures);
                    var matches = fields.Where(f => f.MonoRegister == operand.Indices[0].Immediate && operand.Indices[1].Immediate >= f.MonoRow
                        && operand.Indices[1].Immediate < f.MonoRow + f.Rows && (mask & f.Mask) != 0).ToArray();
                    Require(matches.Length != 0 && (mask & ~matches.Aggregate(0, (m, f) => m | f.Mask)) == 0, "Paired static geometry read lacks complete native role mapping");
                    var addresses = matches.Select(f => Tuple.Create(f.StereoRegister, f.StereoRow + operand.Indices[1].Immediate - f.MonoRow)).Distinct().ToArray();
                    Require(addresses.Length == 1, "Paired static geometry packed native read has ambiguous destinations");
                    expected[operand.Indices[0].WordOffset] = (uint)addresses[0].Item1;
                    expected[operand.Indices[1].WordOffset] = (uint)addresses[0].Item2;
                }
                Require(expected.SequenceEqual(right[n].Words), "Paired static geometry changes source words outside exact native addresses");
            }
        }

        private static byte[] Signature(byte[] original, string name, uint system, int register, int used, uint semantic = 0)
        {
            var result = AppendSignature(original, name, system, register, used);
            WriteUInt32(result, checked(8 + ((int)ReadUInt32(result, 0) - 1) * 24 + 4), semantic);
            return result;
        }

        private static StageConversionResult Vertex(DxbcOriginalPipelineFormat.Decoded source, uint semantic)
        {
            int input = checked((int)source.Inputs.Select(s => s.Register).DefaultIfEmpty(0u).Max() + 1);
            int output = checked((int)source.Outputs.Select(s => s.Register).DefaultIfEmpty(0u).Max() + 1);
            Require(input < 16 && output < 32, "Paired static vertex has no free routing register");
            var temps = source.Shader.Instructions.SingleOrDefault(i => i.Opcode == DclTemps); uint eye = temps == null ? 0 : temps.Words[1];
            RequireLimit(eye < 4096, "Paired static vertex temporary budget exceeded");
            var code = new List<Instruction>(); var changed = new List<int>(); int inserted = 0; bool begun = false;
            void Add(Instruction i) { code.Add(i); inserted++; }
            foreach (var i in source.Shader.Instructions)
            {
                if (!begun && !DxbcOriginalPipelineFormat.IsDeclaration(i.Opcode))
                {
                    Add(NewInstruction(DclInputSgv, new[] { Register(Input, (uint)input, true) }, new[] { InstanceId }));
                    Add(NewInstruction(DclOutput, new[] { Register(Output, (uint)output, true) }));
                    if (temps == null) Add(NewInstruction(DclTemps, new uint[0][], new[] { eye + 1 }));
                    Add(NewInstruction(And, new[] { Register(Temp, eye, true), Register(Input, (uint)input, false), new uint[] { 0x4001u, 1u } }));
                    begun = true;
                }
                if (i.Opcode == DclTemps) { var words = (uint[])i.Words.Clone(); words[1]++; code.Add(DecodeInstruction(words)); changed.Add(i.Offset); }
                else
                {
                    if (i.Opcode == Ret) Add(NewInstruction(Mov, new[] { Register(Output, (uint)output, true), Register(Temp, eye, false) }));
                    code.Add(i);
                }
            }
            var sections = source.Sections.Select(s => new Section(s.Tag, s.Tag == "ISGN" ? Signature(s.Data, "SV_InstanceID", InstanceId, input, 1)
                : s.Tag == "OSGN" ? Signature(s.Data, "ASSET_PIPELINE_EYE" + semantic, 0, output, 14) : s.Data)).ToArray();
            return Result(source, sections, code, changed, inserted, input, output);
        }

        private static StageConversionResult Geometry(DxbcOriginalPipelineFormat.Decoded source, OriginalSpiPipelineStagePlan plan,
            IReadOnlyList<OriginalStaticFirstEyeField> fields, uint semantic, bool declaredLimit)
        {
            int input = checked((int)source.Inputs.Select(s => s.Register).DefaultIfEmpty(0u).Max() + 1);
            int output = checked((int)source.Outputs.Select(s => s.Register).DefaultIfEmpty(0u).Max() + 1);
            Require(input < 32 && output < 32, "Paired static geometry has no free routing register");
            uint points = source.Shader.Instructions.Single(i => i.Opcode == 93).Words[0] >> 11 & 31;
            Require(points == 1 || points == 2 || points == 3, "Paired static geometry requires a nonadjacent primitive");
            var temps = source.Shader.Instructions.SingleOrDefault(i => i.Opcode == DclTemps); uint eye = temps == null ? 0 : temps.Words[1], matrix = eye + 1;
            uint count = eye + 2, limitReached = eye + 3, addedTemps = declaredLimit ? 4u : 2u;
            RequireLimit(eye + addedTemps <= 4096, "Paired static geometry temporary budget exceeded");
            uint maximum = source.Shader.Instructions.Single(i => i.Opcode == 94).Suffix[0];
            var code = new List<Instruction>(); var changed = new List<int>(); int inserted = 0, reads = 0; bool begun = false;
            void Add(Instruction i) { code.Add(i); inserted++; }
            foreach (var i in source.Shader.Instructions)
            {
                if (!begun && !DxbcOriginalPipelineFormat.IsDeclaration(i.Opcode))
                {
                    Add(NewInstruction(DclInput, new[] { new uint[] { 0x201012u, points, (uint)input } }));
                    Add(NewInstruction(DclOutputSiv, new[] { Register(Output, (uint)output, true) }, new[] { RenderTargetArrayIndex }));
                    if (temps == null) Add(NewInstruction(DclTemps, new uint[0][], new[] { eye + addedTemps }));
                    Add(NewInstruction(And, new[] { Register(Temp, eye, true), new uint[] { 0x20100au, 0u, (uint)input }, new uint[] { 0x4001u, 1u } }));
                    Add(NewInstruction(Ishl, new[] { Register(Temp, matrix, true), Register(Temp, eye, false), new uint[] { 0x4001u, 2u } }));
                    if (declaredLimit) Add(NewInstruction(Mov, new[] { Register(Temp, count, true), new uint[] { 0x4001u, 0u } }));
                    begun = true;
                }
                if (i.Opcode == DclTemps) { var words = (uint[])i.Words.Clone(); words[1] += addedTemps; code.Add(DecodeInstruction(words)); changed.Add(i.Offset); continue; }
                if (i.Opcode == DclCb && i.Operands[0].Indices[0].Immediate == plan.StereoBuffer)
                {
                    var words = (uint[])i.Words.Clone(); words[0] |= 0x800u;
                    words[i.Operands[0].Indices[1].WordOffset] = Math.Max(i.Operands[0].Indices[1].Immediate,
                        (uint)fields.Where(f => f.EyeStrideRows != 0).Max(f => f.StereoRow + f.Rows + f.EyeStrideRows));
                    code.Add(DecodeInstruction(words)); changed.Add(i.Offset); continue;
                }
                var rewritten = DxbcSampleExtensions.CopyPrefix(i.Words, i); bool edited = false;
                foreach (var operand in i.Operands)
                {
                    var field = !DxbcOriginalPipelineFormat.IsDeclaration(i.Opcode) && operand.Kind == Cb ? fields.SingleOrDefault(f => f.EyeStrideRows != 0
                        && f.StereoRegister == operand.Indices[0].Immediate && operand.Indices[1].Immediate >= f.StereoRow
                        && operand.Indices[1].Immediate < f.StereoRow + f.Rows) : null;
                    if (field == null) rewritten.AddRange(operand.Words);
                    else
                    {
                        var words = operand.Words.ToArray(); words[0] = words[0] & ~(7u << 25) | 3u << 25;
                        rewritten.AddRange(words); rewritten.AddRange(new uint[] { 0x10000au, field.EyeStrideRows == 4 ? matrix : eye }); edited = true; reads++;
                    }
                }
                rewritten.AddRange(i.Suffix); if (edited) { rewritten[0] = rewritten[0] & 0x80ffffffu | (uint)rewritten.Count << 24; changed.Add(i.Offset); }
                if (i.Opcode == 19 || i.Opcode == 117 || i.Opcode == 119)
                    Add(NewInstruction(Mov, new[] { Register(Output, (uint)output, true), Register(Temp, eye, false) }));
                code.Add(edited ? DecodeInstruction(rewritten.ToArray()) : i);
                if (declaredLimit && (i.Opcode == 19 || i.Opcode == 117 || i.Opcode == 119))
                {
                    // Count vertices across every strip. Returning after the Nth EMIT preserves that vertex
                    // and lets the original stream topology complete or discard its final primitive normally.
                    Add(NewInstruction(30, new[] { Register(Temp, count, true), Register(Temp, count, false), new uint[] { 0x4001u, 1u } }));
                    Add(NewInstruction(Ieq, new[] { Register(Temp, limitReached, true), Register(Temp, count, false), new uint[] { 0x4001u, maximum } }));
                    Add(ConditionalReturn(limitReached));
                }
            }
            var sections = source.Sections.Select(s => new Section(s.Tag, s.Tag == "ISGN" ? Signature(s.Data, "ASSET_PIPELINE_EYE" + semantic, 0, input, 1)
                : s.Tag == "OSGN" ? Signature(s.Data, "SV_RenderTargetArrayIndex", RenderTargetArrayIndex, output, 14) : s.Data)).ToArray();
            var result = Result(source, sections, code, changed, inserted, input, output);
            result.Report.EyeReadCount = reads;
            return result;
        }

        private static StageConversionResult Result(DxbcOriginalPipelineFormat.Decoded source, Section[] sections, List<Instruction> code,
            List<int> changed, int inserted, int input, int output)
        {
            var words = new List<uint> { source.Shader.Version, 0 }; foreach (var i in code) words.AddRange(i.Words); words[1] = (uint)words.Count;
            var data = new byte[words.Count * 4]; for (int n = 0; n < words.Count; n++) WriteUInt32(data, n * 4, words[n]);
            byte[] bytes = SerializeContainer(sections.Select(s => s.Tag == "SHDR" || s.Tag == "SHEX" ? new Section(s.Tag, data) : s).ToArray());
            return new StageConversionResult(bytes, new StageConversionReport { VersionToken = source.Shader.Version,
                Stage = source.Shader.Version >> 16 == 1 ? "Vertex" : "Geometry", StereoInstancing = true,
                OriginalInstructionCount = source.Shader.Instructions.Length, UnchangedOriginalInstructionCount = source.Shader.Instructions.Length - changed.Count,
                ChangedOriginalInstructionOffsets = changed.AsReadOnly(), InsertedInstructionCount = inserted, EyeInputRegister = input, EyeOutputRegister = output,
                RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer = false }, new string[0]);
        }
    }
}
