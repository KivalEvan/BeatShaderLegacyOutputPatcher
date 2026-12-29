using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11ProgramRetargeter
    {
        /// <summary>Proves the unchanged legacy MONO bloom-fog projected UV and scalar eye-offset expression.</summary>
        /// <param name="program">Complete original SM4 vertex DXBC; copied immediately and never modified or retained.</param>
        /// <param name="ratioX">Metadata-derived Float32 horizontal texture-to-screen ratio word.</param>
        /// <param name="ratioY">Metadata-derived Float32 vertical texture-to-screen ratio word.</param>
        /// <param name="offset">Metadata-derived Float32 horizontal eye-offset word.</param>
        /// <param name="eye">Metadata-derived integer eye-index word consumed by ITOF.</param>
        /// <param name="projectionSign">Metadata-derived Float32 projection-sign word.</param>
        /// <param name="varyingSemantic">On success, the ordinary Float32 semantic carrying the proved UV in x/y; otherwise null.</param>
        /// <param name="varyingSemanticIndex">On success, its semantic index; otherwise -1.</param>
        /// <returns>Success only for the exact source expression and exclusive fog-word uses. Malformed DXBC and resource-limit
        /// failures retain their rejection kinds; unmatched expressions, stages, addressing or semantics are Unsupported.</returns>
        /// <remarks>The proof retains every arithmetic node, including both screen-centering operations and DP2 followed by ADD.
        /// It neither rewrites bytecode nor supplies runtime values. Callers must establish typed field ownership, physical eye 0/1,
        /// associated current-camera VP and projection sign, and same-camera/frame ratio, texture, origin, overrides and lifetime.
        /// The complete fragment selector, interpolation and resource linkage must be qualified separately. A successful source proof
        /// does not establish equivalence for arbitrary camera projections or authorize substituting target-vector components.
        /// Only straight-line source arithmetic with direct registers qualifies. Keep input bytes stable while they are copied.</remarks>
        /// <exception cref="ArgumentNullException">The program or a metadata location is null.</exception>
        public static ProgramValidationResult ValidateLegacyBloomFogCoordinates(byte[] program, BufferScalarLocation ratioX,
            BufferScalarLocation ratioY, BufferScalarLocation offset, BufferScalarLocation eye, BufferScalarLocation projectionSign,
            out string varyingSemantic, out int varyingSemanticIndex)
        {
            varyingSemantic = null; varyingSemanticIndex = -1;
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (ratioX == null) throw new ArgumentNullException(nameof(ratioX));
            if (ratioY == null) throw new ArgumentNullException(nameof(ratioY));
            if (offset == null) throw new ArgumentNullException(nameof(offset));
            if (eye == null) throw new ArgumentNullException(nameof(eye));
            if (projectionSign == null) throw new ArgumentNullException(nameof(projectionSign));
            return ValidateBloomFogCoordinates(program, ratioX, ratioY, offset, eye, projectionSign, null, null, null,
                out varyingSemantic, out varyingSemanticIndex, out _);
        }

        /// <summary>Proves unchanged projected bloom UVs using the original physical instance parity as the unsigned eye.</summary>
        /// <param name="program">Complete original SM4 vertex DXBC, copied immediately and never modified or retained.</param>
        /// <param name="plan">Exact immutable original SPI stage metadata, independently associated with this program.</param>
        /// <param name="ratioX">Metadata-derived Float32 horizontal texture-to-screen ratio word.</param>
        /// <param name="ratioY">Metadata-derived Float32 vertical texture-to-screen ratio word.</param>
        /// <param name="offset">Metadata-derived Float32 horizontal eye-offset word.</param>
        /// <param name="projectionSign">Metadata-derived Float32 projection-sign word.</param>
        /// <param name="varyingSemantic">Proved ordinary Float32 x/y varying, or null on rejection.</param>
        /// <param name="varyingSemanticIndex">Proved semantic index, or -1 on rejection.</param>
        /// <returns>A typed result for the exact UTOF(SV_InstanceID &amp; 1), DP2/ADD eye correction and projected UV expression.</returns>
        /// <remarks>This proves coordinates and exclusive fog-word uses only. Callers must independently prove complete source/added
        /// programs, selectors, camera matrices, interpolation, sampling and native physical-eye delivery. The original source
        /// validator rechecks every typed binding and paired buffer address, including BFI(1,2,physical instance,0) matrix indexing.
        /// Relative non-fog reads retain their symbolic index; this API supplies no buffer/address,
        /// resource, producer or draw capability. Unknown control flow and any relative read of a fog buffer reject.</remarks>
        /// <exception cref="ArgumentNullException">The program, plan or a metadata location is null.</exception>
        public static ProgramValidationResult ValidateInstancedBloomFogCoordinates(byte[] program, Original2021StagePlan plan, BufferScalarLocation ratioX,
            BufferScalarLocation ratioY, BufferScalarLocation offset, BufferScalarLocation projectionSign,
            out string varyingSemantic, out int varyingSemanticIndex)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (ratioX == null) throw new ArgumentNullException(nameof(ratioX));
            if (ratioY == null) throw new ArgumentNullException(nameof(ratioY));
            if (offset == null) throw new ArgumentNullException(nameof(offset));
            if (projectionSign == null) throw new ArgumentNullException(nameof(projectionSign));
            return ValidateBloomFogCoordinates(program, ratioX, ratioY, offset, null, projectionSign, plan, null, null,
                out varyingSemantic, out varyingSemanticIndex, out _);
        }

        /// <summary>Proves unchanged SM4/SM5 physical-eye bloom coordinates with the complete original fragment cohort.</summary>
        /// <param name="program">Complete original or byte-identical added SM4/SM5 vertex DXBC; copied before inspection.</param>
        /// <param name="plan">Exact independently associated original SPI vertex metadata.</param>
        /// <param name="fragments">Every compatible original fragment, or independently byte-identical added companion, from the complete model, tier and shared-selector cohort.</param>
        /// <param name="fragmentPlans">Exact original fragment metadata in matching order.</param>
        /// <param name="ratioX">Metadata-derived Float32 horizontal ratio word.</param>
        /// <param name="ratioY">Metadata-derived Float32 vertical ratio word.</param>
        /// <param name="offset">Metadata-derived Float32 horizontal eye-offset word.</param>
        /// <param name="projectionSign">Metadata-derived Float32 projection-sign word.</param>
        /// <param name="varyingSemantic">Proved ordinary Float32 x/y varying, or null on rejection.</param>
        /// <param name="varyingSemanticIndex">Proved semantic index, or -1 on rejection.</param>
        /// <returns>Success only after complete strict source/link or unobserved-carrier source proof and the unchanged physical-eye arithmetic proof pass.</returns>
        /// <remarks>The caller must derive the complete original fragment cohort from immutable original records and qualify every source/added
        /// occurrence, selector and binding; supplying only an effective subset does not establish this contract. Every companion is copied and
        /// checked. A strict source retains all strict fragment/link proofs; only a failed strict vertex may use PreserveWithUnobservedCarrier.
        /// No observed carrier lane, packed layer lane, address, instruction, resource or producer is waived.
        /// Physical dispatch, camera matrices, linked sampling and same-camera/frame publications remain separate obligations. Keep inputs stable
        /// while copied. The existing overload without companions retains its strict carrier-origin contract.</remarks>
        /// <exception cref="ArgumentNullException">A program, plan, companion collection, companion entry or field location is null.</exception>
        public static ProgramValidationResult ValidateInstancedBloomFogCoordinates(byte[] program, Original2021StagePlan plan,
            IReadOnlyList<byte[]> fragments, IReadOnlyList<Original2021StagePlan> fragmentPlans, BufferScalarLocation ratioX,
            BufferScalarLocation ratioY, BufferScalarLocation offset, BufferScalarLocation projectionSign,
            out string varyingSemantic, out int varyingSemanticIndex)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (fragments == null) throw new ArgumentNullException(nameof(fragments));
            if (fragmentPlans == null) throw new ArgumentNullException(nameof(fragmentPlans));
            if (ratioX == null) throw new ArgumentNullException(nameof(ratioX));
            if (ratioY == null) throw new ArgumentNullException(nameof(ratioY));
            if (offset == null) throw new ArgumentNullException(nameof(offset));
            if (projectionSign == null) throw new ArgumentNullException(nameof(projectionSign));
            return ValidateBloomFogCoordinates(program, ratioX, ratioY, offset, null, projectionSign, plan, fragments, fragmentPlans,
                out varyingSemantic, out varyingSemanticIndex, out _);
        }

        // The public single-stage proofs certify xy. The native linked path can
        // also prove a packed pair when the actual SAMPLE reads those same lanes.
        internal static ProgramValidationResult ValidateNativeBloomPair(byte[] vs, Original2021StagePlan vertex,
            byte[] ps, Original2021StagePlan pixel, BufferScalarLocation ratioX, BufferScalarLocation ratioY,
            BufferScalarLocation offset, BufferScalarLocation sign, int texture, int sampler, bool signedPhysicalEye = false)
        {
            var proof = ValidateBloomFogCoordinates(vs, ratioX, ratioY, offset, null, sign, vertex, new[] { ps }, new[] { pixel },
                out string semantic, out int index, out int firstLane, packed: true, signedPhysicalEye: signedPhysicalEye);
            return proof.Success ? ValidateBloomFogSample(ps, pixel, semantic, index, texture, sampler, firstLane) : proof;
        }

        private static ProgramValidationResult ValidateBloomFogCoordinates(byte[] program, BufferScalarLocation ratioX,
            BufferScalarLocation ratioY, BufferScalarLocation offset, BufferScalarLocation eye, BufferScalarLocation projectionSign,
            Original2021StagePlan plan, IReadOnlyList<byte[]> fragments, IReadOnlyList<Original2021StagePlan> fragmentPlans,
            out string varyingSemantic, out int varyingSemanticIndex, out int firstLane, bool packed = false,
            bool signedPhysicalEye = false)
        {
            varyingSemantic = null; varyingSemanticIndex = -1; firstLane = -1;
            bool physicalInstance = plan != null;
            var bytes = (byte[])program.Clone();
            var validity = D3D11ProgramValidator.Validate(bytes);
            if (!validity.Success) return validity;
            try
            {
                if (physicalInstance)
                {
                    Require(plan.Stage == 1 && plan.Stereo && plan.StereoBuffer.HasValue && !plan.BaseBuffer.HasValue
                        && !plan.StructuredBufferRegister.HasValue, "Instanced bloom coordinates require the complete original non-object-instanced SPI vertex plan.");
                    var source = fragments == null ? D3D11Original2021Source.Convert(bytes, plan)
                        : ValidateCompleteBloomSpiSources(bytes, plan, fragments, fragmentPlans);
                    if (!source.Success) return new ProgramValidationResult(source.RejectionKind, source.Diagnostics);
                }
                var fields = physicalInstance ? new[] { ratioX, ratioY, offset, projectionSign }
                    : new[] { ratioX, ratioY, offset, eye, projectionSign };
                Require(fields.Select(BloomFogAddress).Distinct().Count() == fields.Length,
                    "Legacy bloom-fog metadata locations overlap.");
                var sections = ParseContainer(bytes);
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
                Require(shader.Version == 0x10040u || fragments != null && shader.Version == 0x10050u,
                    fragments == null ? "Legacy bloom-fog coordinates require an original SM4 vertex program."
                        : "Bloom-fog coordinates require the separately source-proved SM4/SM5 SPI companion route.");
                foreach (var field in fields)
                    Require(shader.Instructions.Any(instruction => instruction.Opcode == DclCb
                        && instruction.Operands[0].Indices[0].Immediate == field.Register
                        && instruction.Operands[0].Indices[1].Immediate > field.Row),
                        "Legacy bloom-fog metadata word is outside its declared buffer.");
                var nodes = new BloomFogNodes(ratioX, ratioY, offset);
                var trace = new BloomFogTrace(shader, DecodeSignature(sections.Single(section => section.Tag == "OSGN").Data), nodes, plan);
                var position = trace.Signatures.Where(signature => signature.SystemValue == Position).ToArray();
                Require(position.Length == 1 && position[0].SemanticIndex == 0 && position[0].ComponentType == 3 && position[0].Mask == 15,
                    "Legacy bloom-fog coordinates require one complete Float32 SV_Position.");
                var clip = Enumerable.Range(0, 4).Select(lane => trace.Output(position[0].Register, lane)).ToArray();
                var half = nodes.Literal(0x3f000000); var negativeHalf = nodes.Literal(0xbf000000);
                var screenX = nodes.Make("div", nodes.Make("add", nodes.Make("mul", clip[3], half), nodes.Make("mul", clip[0], half)), clip[3]);
                var screenY = nodes.Make("div", nodes.Make("add", nodes.Make("mul", clip[3], half),
                    nodes.Make("mul", nodes.Make("mul", clip[1], nodes.Buffer(projectionSign)), half)), clip[3]);
                BloomFogNode sourceEye;
                if (physicalInstance)
                {
                    var instances = DecodeSignature(sections.Single(section => section.Tag == "ISGN").Data)
                        .Where(input => input.SystemValue == InstanceId).ToArray();
                    Require(instances.Length == 1 && instances[0].Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)
                        && instances[0].SemanticIndex == 0 && instances[0].ComponentType == 1 && instances[0].Mask == 1,
                        "Instanced bloom coordinates require one unsigned physical SV_InstanceID input.");
                    var declarations = shader.Instructions.Where(instruction => instruction.Opcode == DclInputSgv
                        && IsRegister(instruction.Operands[0], Input, instances[0].Register)).ToArray();
                    Require(declarations.Length == 1 && declarations[0].Operands[0].Components == 1
                        && declarations[0].Suffix.SequenceEqual(new[] { InstanceId }), "Physical bloom eye input has no exact system declaration.");
                    // A converted MONO program retains ITOF from its original Int32 eye field.
                    // Both conversions give the same Float32 value for this exact 0-or-1 parity operand.
                    sourceEye = nodes.Make(signedPhysicalEye ? "itof" : "utof",
                        nodes.Make("and", nodes.Make("input:" + instances[0].Register + ":0"), nodes.Literal(1)));
                }
                else sourceEye = nodes.Make("itof", nodes.Buffer(eye));
                var sourceOffset = nodes.Buffer(offset);
                var dot = nodes.Make("dp2", sourceOffset, sourceOffset, sourceEye, sourceEye);
                var correction = nodes.Make("add", dot, nodes.Make("neg", sourceOffset));
                var expectedX = nodes.Make("mad", nodes.Make("add", nodes.Make("add", screenX, correction), negativeHalf), nodes.Buffer(ratioX), half);
                var expectedY = nodes.Make("mad", nodes.Make("add", screenY, negativeHalf), nodes.Buffer(ratioY), half);
                var x = trace.Writes.Where(write => write.Kind == Output && ReferenceEquals(write.Value, expectedX)).ToArray();
                var y = trace.Writes.Where(write => write.Kind == Output && ReferenceEquals(write.Value, expectedY)).ToArray();
                Require(x.Length == 1 && y.Length == 1 && x[0].Register == y[0].Register &&
                    (packed || x[0].Lane == 0) && y[0].Lane == x[0].Lane + 1,
                    "Legacy bloom-fog coordinates do not have the exact projected x/y expression.");
                int lanes = 3 << x[0].Lane;
                Require(ReferenceEquals(trace.Output(x[0].Register, x[0].Lane), expectedX) &&
                    ReferenceEquals(trace.Output(y[0].Register, y[0].Lane), expectedY),
                    "Legacy bloom-fog output coordinates were overwritten.");
                var varyings = trace.Signatures.Where(signature => signature.Register == x[0].Register && signature.SystemValue == 0
                    && signature.ComponentType == 3 && (signature.Mask & lanes) == lanes).ToArray();
                Require(varyings.Length == 1 && varyings[0].SemanticIndex <= int.MaxValue,
                    "Legacy bloom-fog coordinates lack one ordinary Float32 varying semantic.");
                var dotWrites = trace.Writes.Where(write => ReferenceEquals(write.Value, dot)).ToArray();
                var correctionWrites = trace.Writes.Where(write => ReferenceEquals(write.Value, correction)).ToArray();
                Require(dotWrites.Length == 1 && correctionWrites.Length == 1, "Legacy bloom-fog eye correction is ambiguous.");
                var fogReads = trace.Reads.Where(read => BloomFogSame(read.Location, ratioX) || BloomFogSame(read.Location, ratioY)
                    || BloomFogSame(read.Location, offset)).ToArray();
                Require(fogReads.Length == 4
                    && fogReads.Count(read => BloomFogReadMatches(read, ratioX, x[0].Word, Mad, 2, 0)) == 1
                    && fogReads.Count(read => BloomFogReadMatches(read, ratioY, y[0].Word, Mad, 2, 0)) == 1
                    && fogReads.Count(read => BloomFogReadMatches(read, offset, dotWrites[0].Word, 15, 1, 0)) == 1
                    && fogReads.Count(read => BloomFogReadMatches(read, offset, correctionWrites[0].Word, Add, 2, 1)) == 1,
                    "Legacy bloom-fog words have an additional or different executable use.");
                Require(trace.OutputValues.All(pair => !pair.Value.FogDependent || pair.Key / 4 == x[0].Register &&
                    (lanes & (1 << (int)(pair.Key % 4))) != 0),
                    "Legacy bloom-fog value escapes the proved UV pair.");
                firstLane = x[0].Lane;
                varyingSemantic = varyings[0].Name; varyingSemanticIndex = (int)varyings[0].SemanticIndex;
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error)
            { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        private static StageConversionResult ValidateCompleteBloomSpiSources(byte[] program, Original2021StagePlan plan,
            IReadOnlyList<byte[]> fragments, IReadOnlyList<Original2021StagePlan> fragmentPlans)
        {
            var programs = fragments.Select(fragment => fragment == null ? throw new ArgumentNullException(nameof(fragments)) : (byte[])fragment.Clone()).ToArray();
            var plans = fragmentPlans.ToArray();
            if (plans.Any(fragment => fragment == null)) throw new ArgumentNullException(nameof(fragmentPlans));
            Require(programs.Length != 0 && programs.Length == plans.Length, "Bloom coordinates require the complete nonempty fragment cohort and matching plans.");
            var vertex = D3D11Original2021Source.Preserve(program, plan);
            if (!vertex.Success) return D3D11Original2021Source.PreserveWithUnobservedCarrier(program, plan, programs, plans);
            for (int index = 0; index < programs.Length; index++)
            {
                Require(plans[index].Stage == 0 && plans[index].Stereo, "Bloom companions require original SPI fragment source plans.");
                var pixel = D3D11Original2021Source.Preserve(programs[index], plans[index]);
                if (!pixel.Success) return pixel;
                var link = D3D11Original2021Source.ValidateLink(program, plan, programs[index], plans[index]);
                if (!link.Success) return new StageConversionResult(null, null, link.Diagnostics.ToArray(), link.RejectionKind);
            }
            return vertex;
        }

        /// <summary>Proves that an original fragment resource is sampled only with the linked bloom-fog varying's unchanged x/y.</summary>
        /// <param name="program">Complete original SM4 fragment DXBC; copied immediately and never modified or retained.</param>
        /// <param name="varyingSemantic">The ordinary Float32 UV semantic independently proved in the linked original vertex program.</param>
        /// <param name="varyingSemanticIndex">Its original nonnegative semantic index.</param>
        /// <param name="textureRegister">Metadata-derived original Float32 Texture2D register, from 0 through 127.</param>
        /// <param name="samplerRegister">Metadata-derived original ordinary sampler register, from 0 through 15.</param>
        /// <returns>Success only when every actual use of that resource is an ordinary SAMPLE of the exact input x/y using that sampler,
        /// and no other operation consumes the UV lanes. Malformed data and resource limits retain their rejection kinds.</returns>
        /// <remarks>The original resource, sampler and interpolation declarations are inspected and preserved without modification.
        /// This proof does not supply a resource, reinterpret its contents or change its sampling/interpolation behavior. Callers must join
        /// the original metadata, complete relevant selector set and vertex link, then qualify camera/frame/origin, overrides and lifetime.
        /// Reads of other lanes of the same packed input do not grant additional UV or resource use. Keep input bytes stable during its copy.</remarks>
        /// <exception cref="ArgumentNullException">The program or semantic is null.</exception>
        public static ProgramValidationResult ValidateLegacyBloomFogSample(byte[] program, string varyingSemantic, int varyingSemanticIndex,
            int textureRegister, int samplerRegister)
            => ValidateBloomFogSample(program, null, varyingSemantic, varyingSemanticIndex, textureRegister, samplerRegister);

        /// <summary>Proves unchanged SM4/SM5 original-SPI bloom sampling after complete typed source validation.</summary>
        /// <param name="program">Complete original or independently byte-identical added fragment DXBC; copied before inspection.</param>
        /// <param name="plan">Exact independently associated original non-object-instanced SPI fragment metadata.</param>
        /// <param name="varyingSemantic">The ordinary Float32 x/y semantic proved in every compatible original and added vertex.</param>
        /// <param name="varyingSemanticIndex">Original semantic index.</param>
        /// <param name="textureRegister">Metadata-derived ordinary Float32 Texture2D register.</param>
        /// <param name="samplerRegister">Metadata-derived original ordinary sampler register.</param>
        /// <returns>Success only after the unchanged typed source and exact coordinate/resource/interpolation sample proofs pass.</returns>
        /// <remarks>The caller must prove complete source/added stage associations, model/tier/shared-selector links, metadata bindings and
        /// original instruction preservation. No resource, coordinate, layer, input producer or native delivery is supplied. Every actual resource
        /// use must remain the existing exact ordinary SAMPLE of the unchanged x/y pair; unsupported addressing and instructions still reject.
        /// Keep inputs stable while copied. The existing overload without a source plan retains its SM4-only contract.</remarks>
        /// <exception cref="ArgumentNullException">The program, plan or semantic is null.</exception>
        public static ProgramValidationResult ValidateLegacyBloomFogSample(byte[] program, Original2021StagePlan plan,
            string varyingSemantic, int varyingSemanticIndex, int textureRegister, int samplerRegister)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            return ValidateBloomFogSample(program, plan, varyingSemantic, varyingSemanticIndex, textureRegister, samplerRegister);
        }

        internal static ProgramValidationResult ValidateGeometryBloomFogSample(byte[] program, Original2021StagePlan plan,
            string semantic, int index, int texture, int sampler)
            => ValidateBloomFogSample(program, plan, semantic, index, texture, sampler, firstLane: 2, geometryLinked: true);

        private static ProgramValidationResult ValidateBloomFogSample(byte[] program, Original2021StagePlan plan,
            string varyingSemantic, int varyingSemanticIndex, int textureRegister, int samplerRegister, int firstLane = 0,
            bool geometryLinked = false)
        {
            int lanes = 3 << firstLane;
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (varyingSemantic == null) throw new ArgumentNullException(nameof(varyingSemantic));
            var bytes = (byte[])program.Clone();
            var validity = D3D11ProgramValidator.Validate(bytes);
            if (!validity.Success) return validity;
            try
            {
                if (plan != null)
                {
                    Require(plan.Stage == 0 && plan.Stereo && !plan.BaseBuffer.HasValue && !plan.StructuredBufferRegister.HasValue
                        && plan.Buffers.All(buffer => buffer.ElementStrideRows == 0)
                        && plan.Textures.Count(texture => texture.Register == textureRegister && texture.Dimension == 3 && !texture.StereoArray) == 1
                        && plan.Samplers.Contains(samplerRegister), "Original-SPI bloom sampling requires its complete non-object-instanced Texture2D source plan.");
                    if (!geometryLinked)
                    {
                        var source = D3D11Original2021Source.Preserve(bytes, plan);
                        if (!source.Success) return new ProgramValidationResult(source.RejectionKind, source.Diagnostics);
                    }
                }
                RequireValid(textureRegister >= 0 && textureRegister < 128 && samplerRegister >= 0 && samplerRegister < 16,
                    "Invalid legacy bloom-fog texture or sampler metadata register.");
                Require(varyingSemantic.Length != 0 && varyingSemanticIndex >= 0, "Invalid legacy bloom-fog varying semantic.");
                var sections = ParseContainer(bytes);
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
                Require(shader.Version == 0x40u || plan != null && shader.Version == 0x50u,
                    plan == null ? "Legacy bloom-fog sampling requires an original SM4 fragment program."
                        : "Bloom-fog sampling requires a separately typed original-SPI SM4/SM5 source plan.");
                var inputs = DecodeSignature(sections.Single(section => section.Tag == "ISGN").Data);
                var varying = inputs.Where(input => input.Name.Equals(varyingSemantic, StringComparison.OrdinalIgnoreCase)
                    && input.SemanticIndex == varyingSemanticIndex).ToArray();
                Require(varying.Length == 1 && varying[0].SystemValue == 0 && varying[0].ComponentType == 3
                    && (varying[0].Mask & lanes) == lanes && (varying[0].UsedMask & lanes) == lanes,
                    "Legacy bloom-fog sample lacks the linked consumed Float32 x/y varying.");
                uint register = varying[0].Register;
                var inputDeclarations = shader.Instructions.Where(instruction => instruction.Opcode >= 98 && instruction.Opcode <= 100
                    && IsRegister(instruction.Operands[0], Input, register)
                    && (!geometryLinked || (instruction.Operands[0].Components & lanes) != 0)).ToArray();
                Require(inputDeclarations.Length == 1 && inputDeclarations[0].Operands[0].Modifier == 0
                    && (inputDeclarations[0].Operands[0].Components & lanes) == lanes
                    && (inputDeclarations[0].Words[0] >> 11 & 15) >= 1 && (inputDeclarations[0].Words[0] >> 11 & 15) <= 7,
                    "Legacy bloom-fog sample lacks its declared original Float32 interpolation.");
                var textures = shader.Instructions.Where(instruction => instruction.Opcode == 88
                    && IsRegister(instruction.Operands[0], Resource, (uint)textureRegister)).ToArray();
                Require(textures.Length == 1 && (textures[0].Words[0] >> 11 & 31) == 3 && textures[0].Suffix[0] == 0x5555u,
                    "Legacy bloom-fog sample requires its original Float32 Texture2D declaration.");
                var samplers = shader.Instructions.Where(instruction => instruction.Opcode == 90
                    && IsRegister(instruction.Operands[0], Sampler, (uint)samplerRegister)).ToArray();
                Require(samplers.Length == 1 && (samplers[0].Words[0] & 0x00fff800u) == 0,
                    "Legacy bloom-fog sample requires its original ordinary sampler declaration.");
                var readPlan = BloomFogSampleReadPlan(shader); int samples = 0;
                foreach (var instruction in shader.Instructions.Where(instruction => !IsDeclaration(instruction.Opcode)))
                {
                    bool bloomSample = instruction.Opcode == 69 && (plan != null || (instruction.Words[0] & 0x80000000u) == 0)
                        && IsRegister(instruction.Operands[2], Resource, (uint)textureRegister)
                        && instruction.Operands[2].Modifier == 0
                        && IsRegister(instruction.Operands[3], Sampler, (uint)samplerRegister) && instruction.Operands[3].Modifier == 0;
                    for (int index = 0; index < instruction.Operands.Length; index++)
                    foreach (var operand in instruction.Operands[index].Walk())
                    {
                        if (operand.Kind == Resource && operand.Indices[0].Immediate == textureRegister)
                        {
                            Require(bloomSample && index == 2 && ReferenceEquals(instruction.Operands[2], operand),
                                "Legacy bloom-fog resource has a non-SAMPLE, different-sampler or additional use.");
                            DxbcSampleExtensions.ValidateResource(instruction, 3);
                            Require(DxbcSampleExtensions.OperandStart(instruction.Words, instruction.Opcode) <= 3,
                                "Legacy bloom-fog sample cannot add an immediate texture offset to the linked coordinates.");
                            var coordinate = instruction.Operands[1];
                            Require(IsRegister(coordinate, Input, register) && coordinate.Modifier == 0 && coordinate.Selection == 1
                                && (coordinate.Components & 15) == (firstLane | (firstLane + 1) << 2),
                                "Legacy bloom-fog sample coordinates are not the unchanged linked input x/y.");
                            samples++;
                        }
                        if (IsRegister(operand, Input, register))
                        {
                            Require(ReferenceEquals(instruction.Operands[index], operand), "Legacy bloom-fog input is used in relative addressing.");
                            if ((ReadMask(instruction, index, readPlan) & lanes) != 0)
                                Require(bloomSample && index == 1,
                                    "Legacy bloom-fog UV lanes have an unrelated fragment use.");
                        }
                    }
                }
                Require(samples != 0, "Legacy bloom-fog resource has no actual sample.");
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error)
            { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        private static ProgramRetargetingPlan BloomFogSampleReadPlan(Shader shader)
        {
            var textures = new List<TextureSlot>();
            foreach (var declaration in shader.Instructions.Where(instruction => instruction.Opcode == 88))
            {
                int register = (int)declaration.Operands[0].Indices[0].Immediate, dimension = (int)(declaration.Words[0] >> 11 & 31);
                Require(dimension == 3 || dimension == 5 || dimension == 6 || dimension == 8,
                    "Legacy bloom-fog input reads have an unsupported texture dimension.");
                textures.Add(dimension == 8 ? TextureSlot.ForOriginalTexture2DArray(register) : new TextureSlot(register, dimension));
            }
            // Declaration dimensions only support the common instruction-aware read mask.
            // This plan grants no readable buffer, resource provider or runtime admission.
            return new ProgramRetargetingPlan(0, new ConstantBufferSlot[0], textures, new int[0],
                new BufferScalarLocation[0], null, new StereoRowMapping[0], stereoInstancing: false);
        }

        private static ulong BloomFogAddress(BufferScalarLocation location)
            => ((ulong)location.Register * 4096UL + (uint)location.Row) * 4UL + (uint)location.Component;
        private static bool BloomFogSame(BufferScalarLocation first, BufferScalarLocation second)
            => first.Register == second.Register && first.Row == second.Row && first.Component == second.Component;
        private static bool BloomFogReadMatches(BloomFogRead read, BufferScalarLocation location, int word, int opcode, int position, int modifier)
            => BloomFogSame(read.Location, location) && read.Word == word && read.Opcode == opcode && read.Position == position && read.Modifier == modifier;

        private sealed class BloomFogNode
        {
            internal readonly int Id;
            internal readonly bool FogDependent;
            internal BloomFogNode(int id, bool fogDependent) { Id = id; FogDependent = fogDependent; }
        }

        private sealed class BloomFogNodes
        {
            private readonly Dictionary<string, BloomFogNode> values = new Dictionary<string, BloomFogNode>(StringComparer.Ordinal);
            private readonly HashSet<ulong> fogWords;
            private readonly HashSet<int> fogBuffers;
            internal BloomFogNodes(params BufferScalarLocation[] fogLocations)
                { fogWords = new HashSet<ulong>(fogLocations.Select(BloomFogAddress)); fogBuffers = new HashSet<int>(fogLocations.Select(field => field.Register)); }
            internal bool IsFogBuffer(int register) => fogBuffers.Contains(register);
            internal BloomFogNode Make(string kind, params BloomFogNode[] children)
                => Intern(kind, children.Any(child => child.FogDependent), children);
            internal BloomFogNode Buffer(BufferScalarLocation location)
                => Intern("buffer:" + BloomFogAddress(location), fogWords.Contains(BloomFogAddress(location)), new BloomFogNode[0]);
            internal BloomFogNode Literal(uint bits) => Make("literal:" + bits);
            private BloomFogNode Intern(string kind, bool fogDependent, BloomFogNode[] children)
            {
                string key = kind + "(" + string.Join(",", children.Select(child => child.Id)) + ")";
                if (!values.TryGetValue(key, out var result)) values.Add(key, result = new BloomFogNode(values.Count, fogDependent));
                return result;
            }
        }

        private sealed class BloomFogWrite
        {
            internal int Word, Kind, Lane;
            internal uint Register;
            internal BloomFogNode Value;
        }
        private sealed class BloomFogRead
        {
            internal int Word, Opcode, Position, Modifier;
            internal BufferScalarLocation Location;
        }

        private sealed class BloomFogTrace
        {
            internal readonly SignatureElement[] Signatures;
            internal readonly List<BloomFogWrite> Writes = new List<BloomFogWrite>();
            internal readonly List<BloomFogRead> Reads = new List<BloomFogRead>();
            private readonly Dictionary<ulong, BloomFogNode> temporaries = new Dictionary<ulong, BloomFogNode>();
            internal readonly Dictionary<ulong, BloomFogNode> OutputValues = new Dictionary<ulong, BloomFogNode>();
            private readonly BloomFogNodes nodes;
            private readonly uint temporaryCount;
            private readonly bool physicalInstance;
            private readonly Original2021StagePlan sourcePlan;
            private readonly Dictionary<uint, int> inputMasks = new Dictionary<uint, int>();
            private readonly Dictionary<uint, int> outputMasks = new Dictionary<uint, int>();

            internal BloomFogNode Output(uint register, int lane)
            {
                Require(OutputValues.TryGetValue(register * 4UL + (uint)lane, out var result), "Legacy bloom-fog reads an unwritten output.");
                return result;
            }

            internal BloomFogTrace(Shader shader, SignatureElement[] signatures, BloomFogNodes nodes, Original2021StagePlan sourcePlan = null)
            {
                this.nodes = nodes; Signatures = signatures; this.sourcePlan = sourcePlan; physicalInstance = sourcePlan != null;
                Require(shader.Instructions.Count(instruction => instruction.Opcode == Ret) == 1
                    && shader.Instructions.Last().Opcode == Ret, "Legacy bloom-fog proof requires one final return.");
                var temporaryDeclarations = shader.Instructions.Where(instruction => instruction.Opcode == DclTemps).ToArray();
                temporaryCount = temporaryDeclarations.Length == 0 ? 0 : temporaryDeclarations[0].Suffix[0];
                foreach (var declaration in shader.Instructions)
                {
                    bool input = declaration.Opcode >= DclInput && declaration.Opcode <= 97;
                    if (!input && (declaration.Opcode < DclOutput || declaration.Opcode > DclOutputSiv)) continue;
                    var operand = declaration.Operands[0]; var masks = input ? inputMasks : outputMasks;
                    RequireValid(IsRegister(operand, input ? Input : DxbcFormat.Output) && operand.Modifier == 0 && operand.Selection == 0
                        && operand.Indices[0].Immediate < 32,
                        "Invalid or duplicate legacy bloom-fog input/output declaration.");
                    uint register = operand.Indices[0].Immediate;
                    if (masks.TryGetValue(register, out int previous))
                    {
                        RequireValid(physicalInstance && (previous & operand.Components) == 0,
                            "Invalid or duplicate legacy bloom-fog input/output declaration.");
                        masks[register] = previous | operand.Components;
                    }
                    else masks.Add(register, operand.Components);
                }
                foreach (var instruction in shader.Instructions)
                {
                    int opcode = instruction.Opcode;
                    if (IsDeclaration(opcode) || opcode == Ret) continue;
                    Require(opcode == Add || opcode == 14 || opcode == 15 || opcode == Dp3 || opcode == 17
                        || opcode == 43 || opcode == Mad || opcode == Mov || opcode == Mul || opcode == Rsq
                        || physicalInstance && (opcode == And || opcode == Ishl || opcode == 86 || opcode == Bfi || opcode == 24 || opcode == MovC),
                        "Legacy bloom-fog source has an unsupported arithmetic or control-flow instruction.");
                    if (opcode == Bfi)
                    {
                        bool Literal(Operand operand, uint value) => operand.Kind == Immediate32 && operand.Modifier == 0
                            && operand.Literals.Length == 1 && operand.Literals[0] == value;
                        var instance = instruction.Operands[3];
                        var declarations = shader.Instructions.Where(declaration => declaration.Opcode == DclInputSgv
                            && declaration.Suffix.SequenceEqual(new[] { InstanceId })).ToArray();
                        Require(physicalInstance && declarations.Length == 1 && Literal(instruction.Operands[1], 1)
                            && Literal(instruction.Operands[2], 2) && Literal(instruction.Operands[4], 0)
                            && IsRegister(instance, Input, declarations[0].Operands[0].Indices[0].Immediate)
                            && instance.Selection == 2 && instance.Components == 0 && instance.Modifier == 0,
                            "Bloom stereo indexing requires the exact source BFI(1,2,physical instance,0).");
                    }
                    var destination = instruction.Operands[0];
                    Require((IsRegister(destination, Temp) || IsRegister(destination, DxbcFormat.Output)) && destination.Selection == 0
                        && destination.Modifier == 0, "Legacy bloom-fog proof requires one direct masked destination.");
                    Require((instruction.Words[0] & (0x80000000u | 0x2000u)) == 0,
                        "Legacy bloom-fog proof does not qualify extended or saturated arithmetic.");
                    if (destination.Kind == Temp) RequireValid(destination.Indices[0].Immediate < temporaryCount, "Undeclared legacy bloom-fog temporary.");
                    else RequireValid(outputMasks.TryGetValue(destination.Indices[0].Immediate, out int outputMask)
                        && (destination.Components & ~outputMask) == 0, "Undeclared legacy bloom-fog output component.");
                    int active = opcode == 15 ? 3 : opcode == Dp3 ? 7 : opcode == 17 ? 15 : destination.Components;
                    var sources = new BloomFogNode[instruction.Operands.Length - 1][];
                    for (int index = 1; index < instruction.Operands.Length; index++)
                    {
                        var operand = instruction.Operands[index];
                        if (operand.Kind == Cb)
                        {
                            bool relative = operand.Indices.Any(address => address.Relative != null);
                            Require(!relative || IsProvedRelative(operand), physicalInstance
                                ? "Bloom-fog proof excludes relative fog buffers and unknown buffer indices."
                                : "Legacy bloom-fog proof excludes relative buffers.");
                            if (!relative)
                            {
                                int mask = ReadMask(instruction, index, null);
                                for (int lane = 0; lane < 4; lane++) if ((mask & 1 << lane) != 0)
                                    Reads.Add(new BloomFogRead { Word = instruction.Offset, Opcode = opcode, Position = index, Modifier = operand.Modifier,
                                        Location = new BufferScalarLocation((int)operand.Indices[0].Immediate, (int)operand.Indices[1].Immediate, lane) });
                            }
                        }
                        sources[index - 1] = new BloomFogNode[4];
                        for (int lane = 0; lane < 4; lane++) if ((active & 1 << lane) != 0)
                            sources[index - 1][lane] = Read(operand, lane);
                    }
                    for (int lane = 0; lane < 4; lane++) if ((destination.Components & 1 << lane) != 0)
                    {
                        BloomFogNode value;
                        if (opcode == Mov) value = sources[0][lane];
                        else if (opcode == 15 || opcode == Dp3 || opcode == 17)
                            value = nodes.Make(opcode == 15 ? "dp2" : opcode == Dp3 ? "dp3" : "dp4",
                                sources.SelectMany(source => source.Take(opcode - 13)).ToArray());
                        else value = nodes.Make(opcode == Add ? "add" : opcode == 14 ? "div" : opcode == 43 ? "itof"
                            : opcode == 24 ? "eq" : opcode == MovC ? "movc"
                            : opcode == And ? "and" : opcode == Ishl ? "ishl" : opcode == 86 ? "utof" : opcode == Bfi ? "bfi"
                            : opcode == Mad ? "mad" : opcode == Mul ? "mul" : "rsq", sources.Select(source => source[lane]).ToArray());
                        uint register = destination.Indices[0].Immediate;
                        (destination.Kind == Temp ? temporaries : OutputValues)[register * 4UL + (uint)lane] = value;
                        Writes.Add(new BloomFogWrite { Word = instruction.Offset, Kind = destination.Kind, Register = register, Lane = lane, Value = value });
                    }
                }
            }

            private BloomFogNode Read(Operand operand, int position)
            {
                Require(operand.Indices.All(index => index.Relative == null)
                    || IsProvedRelative(operand),
                    "Legacy bloom-fog proof excludes relative addressing.");
                Require(operand.Kind == Immediate32 || operand.Selection == 1 || operand.Selection == 2, "Legacy bloom-fog source requires a swizzle or scalar selection.");
                int lane = operand.Selection == 1 ? operand.Components >> (position * 2) & 3 : operand.Selection == 2 ? operand.Components : position;
                BloomFogNode value;
                if (operand.Kind == Immediate32) value = nodes.Literal(operand.Literals.Length == 1 ? operand.Literals[0] : operand.Literals[lane]);
                else if (IsRegister(operand, Input))
                {
                    RequireValid(inputMasks.TryGetValue(operand.Indices[0].Immediate, out int mask) && (mask & 1 << lane) != 0,
                        "Undeclared legacy bloom-fog input component.");
                    value = nodes.Make("input:" + operand.Indices[0].Immediate + ":" + lane);
                }
                else if (IsRegister(operand, Temp))
                {
                    RequireValid(operand.Indices[0].Immediate < temporaryCount, "Undeclared legacy bloom-fog temporary.");
                    Require(temporaries.TryGetValue(operand.Indices[0].Immediate * 4UL + (uint)lane, out value), "Legacy bloom-fog reads an undefined temporary lane.");
                }
                else if (operand.Kind == Cb)
                {
                    var relative = operand.Indices[1].Relative;
                    if (relative == null) value = nodes.Buffer(new BufferScalarLocation((int)operand.Indices[0].Immediate, (int)operand.Indices[1].Immediate, lane));
                    else
                    {
                        Require(physicalInstance && IsRegister(relative, Temp) && relative.Selection == 2 && relative.Modifier == 0,
                            "Instanced bloom coordinates require a defined direct scalar relative index.");
                        value = nodes.Make("relative-buffer:" + operand.Indices[0].Immediate + ":" + operand.Indices[1].Immediate + ":" + lane, Read(relative, 0));
                    }
                }
                else throw new UnsupportedProgramException("Legacy bloom-fog source uses an unsupported operand kind.");
                Require(operand.Modifier == 0 || operand.Modifier == 1, "Legacy bloom-fog proof excludes absolute-value modifiers.");
                return operand.Modifier == 1 ? nodes.Make("neg", value) : value;
            }

            private bool IsProvedRelative(Operand operand)
                => physicalInstance && operand.Kind == Cb && operand.Indices.Length == 2 && operand.Indices[0].Relative == null
                    && operand.Indices[1].Relative != null && !nodes.IsFogBuffer((int)operand.Indices[0].Immediate)
                    && operand.Indices[0].Immediate == sourcePlan.StereoBuffer.Value
                    && sourcePlan.StereoBanks.Any(bank => operand.Indices[1].Immediate >= bank.SourceRow
                        && operand.Indices[1].Immediate < bank.SourceRow + bank.RowCount / 2);
        }
    }
}
