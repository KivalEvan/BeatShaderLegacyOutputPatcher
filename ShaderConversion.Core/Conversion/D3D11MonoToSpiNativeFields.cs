using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>An independently qualified original static native matrix or camera bank.</summary>
    public sealed class MonoNativeStereoField
    {
        /// <summary>Creates a field mapping in sixteen-byte rows. Matrices use four rows and four-row eye stride; camera.xyz uses one row and one-row eye stride.</summary>
        /// <param name="sourceRegister">Original constant-buffer slot, from zero through fourteen.</param>
        /// <param name="sourceRow">Nonnegative original row; the complete field must fit within 4,096 rows.</param>
        /// <param name="rows">Four rows for a matrix, or one row for camera.xyz.</param>
        /// <param name="targetRow">Matrix banks start at row 0, 8, 16, 24, 32 or 56. The camera position bank starts at row 64.</param>
        /// <exception cref="ArgumentOutOfRangeException">A source slot, extent or target bank is unsupported.</exception>
        public MonoNativeStereoField(int sourceRegister, int sourceRow, int rows, int targetRow)
        {
            if (sourceRegister < 0 || sourceRegister >= 15 || sourceRow < 0 || (long)sourceRow + rows > 4096
                || !(rows == 4 && (targetRow == 0 || targetRow == 8 || targetRow == 16 || targetRow == 24 || targetRow == 32 || targetRow == 56) || rows == 1 && targetRow == 64))
                throw new ArgumentOutOfRangeException();
            SourceRegister = sourceRegister; SourceRow = sourceRow; Rows = rows; TargetRow = targetRow;
        }
        /// <summary>Original buffer register.</summary>
        public int SourceRegister { get; }
        /// <summary>First original row.</summary>
        public int SourceRow { get; }
        /// <summary>Original field row count and target eye stride.</summary>
        public int Rows { get; }
        /// <summary>First target eye row in the native 66-row stereo buffer.</summary>
        public int TargetRow { get; }
        internal bool NegateForwardColumn { get; private set; }
        internal static MonoNativeStereoField CameraToWorld(int slot, int row)
            => new MonoNativeStereoField(slot, row, 4, 24) { NegateForwardColumn = true };
    }

    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Proves the generated vertex-layer and fragment-eye semantic link. Stage-local signature register numbers may differ.</summary>
        /// <param name="vertex">Complete converted vertex DXBC, copied before reading.</param>
        /// <param name="fragment">Complete converted fragment DXBC, copied before reading.</param>
        /// <returns>Typed structural evidence. This does not prove a native draw or OPTIONS3 support.</returns>
        /// <exception cref="ArgumentNullException">A vertex or fragment program is null.</exception>
        public static ProgramValidationResult ValidateNativeFieldEyeLink(byte[] vertex, byte[] fragment)
        {
            if (vertex == null) throw new ArgumentNullException(nameof(vertex));
            if (fragment == null) throw new ArgumentNullException(nameof(fragment));
            try
            {
                SignatureElement Eye(byte[] data, bool output)
                {
                    var sections = ParseContainer((byte[])data.Clone());
                    var signature = DecodeSignature(sections.Single(s => s.Tag == (output ? "OSGN" : "ISGN")).Data);
                    var elements = signature.Where(s => s.SystemValue == RenderTargetArrayIndex).ToArray();
                    Require(elements.Length == 1 && elements[0].Name.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase)
                        && elements[0].SemanticIndex == 0 && elements[0].ComponentType == 1 && elements[0].Mask == 1
                        && elements[0].UsedMask == (output ? 14 : 1), "Generated native-field eye signature differs from the UInt32 rasterizer layer contract");
                    return elements[0];
                }
                Eye(vertex, true); Eye(fragment, false);
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error) { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        /// <summary>Adds SPI mechanics and relocates only independently proved static native view/projection/camera reads.</summary>
        /// <param name="program">Original complete SM4 or SM5 DXBC; copied and never modified or retained.</param>
        /// <param name="sourcePlan">Complete original buffer/resource metadata, with stereo disabled and no instance descriptors.</param>
        /// <param name="fields">Original native field locations and exact pinned target banks, copied before rewriting.</param>
        /// <param name="targetRegister">A previously unused buffer register, carrying native UnityStereoViewBuffer/1056.</param>
        /// <param name="eyeLocations">Independently qualified original Int32 unity_StereoEyeIndex locations.</param>
        /// <returns>Caller-owned DXBC and exact instruction evidence, or typed rejection without partial output.</returns>
        /// <remarks>Original groups, unread fields, padding, resources, arithmetic and control flow remain intact. Only static native field operands gain
        /// the generated rasterizer-eye address, and only requested original eye reads become that eye. The caller must prove every source stage link,
        /// pass role, metadata/envelope agreement and native field semantics. Same-eye matrices/camera/layer, original full-group values/precedence,
        /// equal unchanged camera scalars across both eyes, OPTIONS3 and draw scheduling remain unfulfilled runtime obligations. This supplies no values,
        /// aliases, resource producer or runtime admission. Calls share no mutable state; do not mutate inputs during their copies.</remarks>
        /// <exception cref="ArgumentNullException">A program, source plan, field sequence or eye-location sequence is null.</exception>
        public static StageConversionResult ConvertNativeFields(byte[] program, ProgramRetargetingPlan sourcePlan,
            IEnumerable<MonoNativeStereoField> fields, int targetRegister, IEnumerable<BufferScalarLocation> eyeLocations)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (sourcePlan == null) throw new ArgumentNullException(nameof(sourcePlan));
            if (fields == null) throw new ArgumentNullException(nameof(fields));
            if (eyeLocations == null) throw new ArgumentNullException(nameof(eyeLocations));
            try { return RewriteNativeFields((byte[])program.Clone(), sourcePlan, fields.ToArray(), targetRegister, eyeLocations.ToArray(), null); }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        /// <summary>Relocates qualified native fields and samples one original full-view capture as a physical-eye array.</summary>
        /// <param name="program">Complete original pixel DXBC, copied before inspection.</param>
        /// <param name="sourcePlan">Complete original static MONO metadata with unchanged Texture2D declarations.</param>
        /// <param name="fields">Independently qualified native fields.</param>
        /// <param name="targetRegister">Fresh native stereo-buffer slot.</param>
        /// <param name="eyeLocations">Qualified original eye-index fields.</param>
        /// <param name="captureTextureRegister">Exact original non-multisampled FLOAT Texture2D capture register.</param>
        /// <returns>Converted DXBC and instruction evidence, or a typed rejection.</returns>
        /// <remarks>Original XY coordinates, modifiers, derivatives, bias and sampling arithmetic remain unchanged; only the resource dimension and
        /// appended array layer change. The caller must establish capture identity, complete source links, absent or separately proved texel-size
        /// dependencies, and a full-view resource for each physical eye with matching dimensions, orientation, sampler and lifetime. This supplies no producer.</remarks>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        public static StageConversionResult ConvertNativeCaptureFields(byte[] program, ProgramRetargetingPlan sourcePlan,
            IEnumerable<MonoNativeStereoField> fields, int targetRegister, IEnumerable<BufferScalarLocation> eyeLocations, int captureTextureRegister)
            => ConvertNativeCaptureFields(program, sourcePlan, fields, targetRegister, eyeLocations, captureTextureRegister, null);

        internal static StageConversionResult ConvertNativeCaptureFields(byte[] program, ProgramRetargetingPlan sourcePlan,
            IEnumerable<MonoNativeStereoField> fields, int targetRegister, IEnumerable<BufferScalarLocation> eyeLocations,
            int captureTextureRegister, Dictionary<int, int> additionalColors)
        {
            if (program == null || sourcePlan == null || fields == null || eyeLocations == null) throw new ArgumentNullException();
            try { return RewriteNativeFields((byte[])program.Clone(), sourcePlan, fields.ToArray(), targetRegister, eyeLocations.ToArray(),
                captureTextureRegister, additionalColors: additionalColors); }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        // SV_IsFrontFace is supplied by the rasterizer. A pixel-only scalar at the
        // end of the original signature can occupy the vertex stage's new layer
        // register. Exchange just those two complete, dedicated scalar registers.
        internal static byte[] AlignCaptureFrontFace(byte[] pixel, int vertexLayer)
        {
            var sections = ParseContainer(pixel);
            var inputs = sections.Single(s => s.Tag == "ISGN");
            var signature = DecodeSignature(inputs.Data);
            Require(signature.Length >= 2, "Missing capture input signature");
            var face = signature[signature.Length - 2];
            var eye = signature[signature.Length - 1];
            Require(face.SystemValue == IsFrontFace && face.Register == vertexLayer && face.Mask == 1 &&
                face.SemanticIndex == 0 && face.ComponentType == 1 && face.Name.Equals("SV_IsFrontFace", StringComparison.OrdinalIgnoreCase) &&
                eye.SystemValue == RenderTargetArrayIndex && eye.Register == face.Register + 1 && eye.Mask == 1 &&
                eye.UsedMask == 1 && eye.SemanticIndex == 0 && eye.ComponentType == 1,
                "Capture layer does not follow a separate front-face scalar");
            for (int i = 0; i < signature.Length - 2; i++)
                Require(signature[i].Register < face.Register && signature[i].SystemValue != IsFrontFace &&
                    signature[i].SystemValue != RenderTargetArrayIndex, "Capture rasterizer input overlaps a varying");

            // ISGN stores 24-byte records after its count and offset. Move the
            // semantics and their read masks together, leaving register order intact.
            const int stride = 24;
            int offset = 8 + (signature.Length - 2) * stride;
            for (int i = offset; i < offset + stride; ++i)
            {
                byte value = inputs.Data[i];
                inputs.Data[i] = inputs.Data[i + stride];
                inputs.Data[i + stride] = value;
            }
            WriteUInt32(inputs.Data, offset + 16, face.Register);
            WriteUInt32(inputs.Data, offset + stride + 16, eye.Register);
            var code = DxbcProgramModel.ShaderSection(sections);
            var shader = DecodeShader(code.Data);
            DxbcProgramModel.RequireStage(shader.Version, 0);
            var relocated = new List<Instruction>(shader.Instructions.Length);
            foreach (var instruction in shader.Instructions)
            {
                uint[] words = null;
                foreach (var operand in instruction.Operands)
                {
                    foreach (var index in operand.Indices)
                        Require(index.Relative == null || !index.Relative.Walk().Any(x => x.Kind == Input),
                            "Indirect capture input cannot be relocated");
                    if (operand.Kind != Input) continue;
                    Require(operand.Indices.Length == 1 && operand.Indices[0].Relative == null, "Unexpected capture input index");
                    var register = operand.Indices[0];
                    if (register.Immediate != face.Register && register.Immediate != eye.Register) continue;
                    words ??= instruction.Words.ToArray();
                    words[register.WordOffset] = register.Immediate == face.Register ? eye.Register : face.Register;
                }
                relocated.Add(words == null ? instruction : DecodeOwnedInstruction(words));
            }
            code.Data = EncodeShader(shader.Version, relocated);
            return SerializeContainer(sections);
        }

        internal static StageConversionResult ConvertNativeMeshFields(byte[] program, ProgramRetargetingPlan sourcePlan,
            IEnumerable<MonoNativeStereoField> fields, int targetRegister, bool allowVertexId, int? captureTextureRegister = null)
        {
            if (program == null || sourcePlan == null || fields == null) throw new ArgumentNullException();
            try { return RewriteNativeFields((byte[])program.Clone(), sourcePlan, fields.ToArray(), targetRegister,
                Array.Empty<BufferScalarLocation>(), captureTextureRegister, mesh: true, allowVertexId: allowVertexId); }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        private static StageConversionResult RewriteNativeFields(byte[] data, ProgramRetargetingPlan sourcePlan,
            MonoNativeStereoField[] fields, int targetRegister, BufferScalarLocation[] eyeLocations, int? captureTextureRegister, bool mesh = false,
            bool allowVertexId = false, Dictionary<int, int> additionalColors = null)
        {
            var instances = sourcePlan.InstanceStage;
            bool indexed = instances != null;
            var particle = sourcePlan.ProceduralParticle;
            bool logicalId = indexed || particle != null;
            RequireValid((sourcePlan.Stage == 0 || sourcePlan.Stage == 1) && !sourcePlan.StereoInstancing && !sourcePlan.ForwardEye
                && sourcePlan.StereoBuffer == null && sourcePlan.StereoRows.Count == 0 && sourcePlan.EyeLocations.Count == 0
                && sourcePlan.ObjectInstancing == null && (!indexed || mesh && instances.Mode == OriginalObjectInstanceMode.OriginalMono) && (particle == null ||
                    !indexed && mesh && sourcePlan.Stage == 1 && particle.TransformOnly && !particle.PairedStereo)
                && sourcePlan.PerEyeScalarTail == null && sourcePlan.SignedScalarInputRanges.Count == 0
                && sourcePlan.Textures.All(t => !t.StereoArray), "Native-field source plan must preserve original static MONO inputs");
            RequireValid(!captureTextureRegister.HasValue || sourcePlan.Stage == 0 && sourcePlan.Textures.Count(texture =>
                texture.Register == captureTextureRegister.Value && texture.Dimension == 3) == 1,
                "Native capture conversion requires one exact original pixel Texture2D");
            if (additionalColors != null)
            {
                RequireValid(captureTextureRegister.HasValue && !additionalColors.ContainsKey(captureTextureRegister.Value) &&
                    sourcePlan.Textures.Count(t => t.Dimension == 3 && additionalColors.ContainsKey(t.Register)) == additionalColors.Count,
                    "Additional captures must have distinct pixel Texture2D registers");
            }
            RequireValid(fields.All(f => f != null) && targetRegister >= 0 && targetRegister < 15
                && !sourcePlan.Buffers.Any(b => b.Register == targetRegister), "Native-field target must be a fresh source-free slot");
            RequireValid(fields.SelectMany(f => Enumerable.Range(f.SourceRow, f.Rows).Select(r => Tuple.Create(f.SourceRegister, r))).Distinct().Count()
                == fields.Sum(f => f.Rows) && fields.Select(f => f.TargetRow).Distinct().Count() == fields.Length,
                "Overlapping native-field banks");
            foreach (var f in fields)
            {
                var buffer = sourcePlan.Buffers.SingleOrDefault(b => b.Register == f.SourceRegister);
                RequireValid(buffer != null && buffer.ReadableMasks != null && f.SourceRow + f.Rows <= buffer.Rows
                    && Enumerable.Range(f.SourceRow, f.Rows).All(r => buffer.ReadableMasks[r] == (f.Rows == 4 ? 15 : 7)),
                    "Native-field bank is not independently defined by original metadata");
            }
            var sourceSections = ParseContainer(data); var original = DecodeShader(DxbcProgramModel.ShaderSection(sourceSections).Data);
            Require((original.Version >> 16) == sourcePlan.Stage && ((original.Version & 0xffffu) == 0x40u || (original.Version & 0xffffu) == 0x50u),
                "Native-field conversion requires original SM4 or SM5 stages");
            Require(original.Instructions.All(i => i.Operands.SelectMany(o => o.Walk()).All(o => o.Indices.All(x => x.Relative == null) ||
                    indexed && o.Kind == Cb && instances.Arrays.Any(a => a.Register == o.Indices[0].Immediate))),
                "Native-field conversion requires static original indices");
            foreach (var field in fields.Where(f => sourcePlan.Stage == 1 && f.TargetRow == 32))
                Require(Enumerable.Range(field.SourceRow, 4).All(row => original.Instructions.Where(i => !IsDeclaration(i.Opcode)).SelectMany(i => i.Operands)
                    .Any(o => o.Kind == Cb && o.Indices[0].Immediate == field.SourceRegister && o.Indices[1].Immediate == row)),
                    "Viewer native VP must retain all four original compiled matrix-row reads");
            var textures = sourcePlan.Textures.Select(texture => captureTextureRegister == texture.Register ||
                additionalColors?.ContainsKey(texture.Register) == true
                ? new TextureSlot(texture.Register, texture.Dimension, stereoArray: true) : texture).ToArray();
            var paired = instances?.PairPackedMesh();
            var spi = new ProgramRetargetingPlan(sourcePlan.Stage, sourcePlan.Buffers, textures, sourcePlan.Samplers,
                eyeLocations, null, new StereoRowMapping[0], true, true, null, Array.Empty<SignedScalarInputRange>(), null, paired,
                particle == null ? null : new OriginalProceduralParticleInstancingPlan(particle.BaseBufferRegister,
                    particle.InputRegister, particle.TransfersUnusedInstanceId, true));
            var converted = allowVertexId ? D3D11ProgramRetargeter.ConvertWithTypedOriginalVertexId(data, spi) : D3D11ProgramRetargeter.Convert(data, spi);
            if (!converted.Success) return converted;
            var sections = ParseContainer(converted.Program); var code = DxbcProgramModel.ShaderSection(sections);
            var shader = DecodeShader(code.Data);
            uint temporary = shader.Instructions.Single(i => i.Opcode == DclTemps).Suffix[0] - (captureTextureRegister.HasValue ? 2u : 1u);
            var changed = new HashSet<int>(converted.Report.ChangedOriginalInstructionOffsets);
            foreach (var i in original.Instructions.Where(i => !IsDeclaration(i.Opcode)))
                if (i.Operands.Any(o => o.Kind == Cb && fields.Any(f => o.Indices[0].Immediate == f.SourceRegister
                    && o.Indices[1].Immediate >= f.SourceRow && o.Indices[1].Immediate < f.SourceRow + f.Rows))) changed.Add(i.Offset);
            var output = new List<Instruction>(); bool declarationInserted = fields.Length == 0, strideInserted = false;
            foreach (var instruction in shader.Instructions)
            {
                if (!declarationInserted && !IsDeclaration(instruction.Opcode))
                {
                    output.Add(DecodeInstruction(new uint[] { 0x04000859u, 0x00208e46u, (uint)targetRegister, 66 }));
                    declarationInserted = true;
                }
                // Preserve every untouched instruction verbatim, including extended
                // structured loads. Only a relocated operand needs a fresh word list.
                List<uint> words = null;
                foreach (var operand in instruction.Operands)
                {
                    var mapping = !IsDeclaration(instruction.Opcode) && operand.Kind == Cb
                        ? fields.SingleOrDefault(f => operand.Indices[0].Immediate == f.SourceRegister
                            && operand.Indices[1].Immediate >= f.SourceRow && operand.Indices[1].Immediate < f.SourceRow + f.Rows) : null;
                    if (mapping == null) { words?.AddRange(operand.Words); continue; }
                    if (words == null)
                    {
                        words = new List<uint>(instruction.Words.Length + 2);
                        for (int i = 0; i < operand.Start; i++) words.Add(instruction.Words[i]);
                    }
                    var address = operand.Words.ToList(); address[0] |= 3u << 25;
                    address[operand.Indices[0].WordOffset - operand.Start] = (uint)targetRegister;
                    address[operand.Indices[1].WordOffset - operand.Start] = (uint)(mapping.TargetRow + operand.Indices[1].Immediate - mapping.SourceRow);
                    address.AddRange(mapping.Rows == 4 ? new uint[] { logicalId ? 0x10002au : 0x10001au, temporary } : Register(Temp, temporary, false));
                    if (mapping.NegateForwardColumn && operand.Indices[1].Immediate == mapping.SourceRow + 2)
                        words.AddRange(D3D11CurrentUrpForwardAdapter.CameraForwardColumn(instruction, operand, address.ToArray()));
                    else words.AddRange(address);
                }
                if (words != null)
                {
                    words.AddRange(instruction.Suffix);
                    RequireLimit(words.Count <= 127, "Native field rewrite exceeds the instruction length field");
                    words[0] = words[0] & 0x80ffffffu | (uint)words.Count << 24;
                    output.Add(DecodeOwnedInstruction(words.ToArray()));
                }
                else output.Add(instruction);
                if (!strideInserted && instruction.Opcode == And && IsRegister(instruction.Operands[0], Temp, temporary))
                {
                    if (fields.Any(f => f.Rows == 4)) output.Add(NewInstruction(Ishl, new[] { new uint[] { logicalId ? 0x100042u : 0x100022u, temporary },
                        Register(Temp, temporary, false), new uint[] { 0x4001, 2 } }));
                    strideInserted = true;
                }
            }
            RequireValid(declarationInserted && strideInserted, "Missing generated native-field declaration or eye initialization");
            var bytes = SerializeContainer(sections.Select(s => s == code ? new Section(s.Tag, EncodeShader(shader.Version, output)) : s).ToArray());
            var validation = D3D11ProgramValidator.Validate(bytes);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            validation = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(bytes);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            foreach (var operand in output.Where(i => !IsDeclaration(i.Opcode)).SelectMany(i => i.Operands).Where(o => o.Kind == Cb && o.Indices[0].Immediate == targetRegister))
            {
                var row = operand.Indices[1].Immediate; var mapping = fields.SingleOrDefault(f => row >= f.TargetRow && row < f.TargetRow + f.Rows);
                var relative = operand.Indices[1].Relative;
                RequireValid(mapping != null && relative != null && IsRegister(relative, Temp, temporary) && relative.Selection == 2
                    && relative.Components == (mapping.Rows == 4 ? logicalId ? 2 : 1 : 0) && row + mapping.Rows < 66,
                    "Final native-field address does not cover the exact two-eye bank");
            }
            var report = converted.Report; report.InsertedInstructionCount += (fields.Length == 0 ? 0 : 1) + (fields.Any(f => f.Rows == 4) ? 1 : 0);
            report.ChangedOriginalInstructionOffsets = Array.AsReadOnly(changed.OrderBy(o => o).ToArray());
            report.UnchangedOriginalInstructionCount = original.Instructions.Length - changed.Count;
            RequireValid(output.Count == report.OriginalInstructionCount + report.InsertedInstructionCount,
                "Native-field report differs from final instruction count");
            return new StageConversionResult(bytes, report, new string[0]);
        }
    }
}
