using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Checks static source variants whose complete native field layouts differ only through explicit address associations.</summary>
    public static class D3D11OriginalStaticSourcePair
    {
        /// <summary>Validates both unchanged stages and every compiled word after the supplied complete field mapping.</summary>
        /// <param name="first">Original stage bytes; never modified.</param>
        /// <param name="firstPlan">Complete static source layout, without stereo or instance mechanics.</param>
        /// <param name="second">Corresponding original stage bytes; never modified.</param>
        /// <param name="secondPlan">Complete static layout for the second variant of the same stage.</param>
        /// <param name="fields">Independently established native field associations with zero eye stride.</param>
        /// <returns>Typed pair evidence, or a rejection without any generated program.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <remarks>All typed components must be associated exactly once. Signatures, resources and non-address words remain identical.
        /// Relative native addresses and existing eye/instance mechanisms reject. This proves source correspondence, not native values,
        /// source-eye association, pass scheduling, viewport interpretation or runtime admission.</remarks>
        public static ProgramValidationResult Validate(byte[] first, ProgramRetargetingPlan firstPlan, byte[] second,
            ProgramRetargetingPlan secondPlan, IEnumerable<OriginalStaticFirstEyeField> fields)
        {
            if (first == null || firstPlan == null || second == null || secondPlan == null || fields == null)
                throw new ArgumentNullException();
            try
            {
                var maps = fields.ToArray();
                bool Static(ProgramRetargetingPlan p) => (p.Stage == 0 || p.Stage == 1) && !p.StereoInstancing && !p.ForwardEye
                    && p.StereoBuffer == null && p.StereoRows.Count == 0 && p.EyeLocations.Count == 0
                    && p.ObjectInstancing == null && p.InstanceStage == null && p.ProceduralParticle == null
                    && p.PerEyeScalarTail == null && p.SignedScalarInputRanges.Count == 0 && p.Textures.All(t => !t.StereoArray);
                Require(Static(firstPlan) && Static(secondPlan) && firstPlan.Stage == secondPlan.Stage,
                    "Static source pair requires matching stages without eye or instance mechanisms");
                Require(firstPlan.Textures.Select(t => Tuple.Create(t.Register, t.Dimension)).SequenceEqual(secondPlan.Textures.Select(t => Tuple.Create(t.Register, t.Dimension)))
                    && firstPlan.Samplers.SequenceEqual(secondPlan.Samplers), "Static source pair changes native resource slots");
                var aMasks = firstPlan.Buffers.ToDictionary(b => b.Register, b => new int[b.Rows]);
                var bMasks = secondPlan.Buffers.ToDictionary(b => b.Register, b => new int[b.Rows]);
                foreach (var field in maps)
                {
                    RequireValid(field != null && field.EyeStrideRows == 0 && aMasks.ContainsKey(field.MonoRegister)
                        && bMasks.ContainsKey(field.StereoRegister), "Static source pair has an invalid field association");
                    var a = aMasks[field.MonoRegister]; var b = bMasks[field.StereoRegister];
                    RequireValid((long)field.MonoRow + field.Rows <= a.Length && (long)field.StereoRow + field.Rows <= b.Length,
                        "Static source pair field leaves its declared native extent");
                    for (int row = 0; row < field.Rows; row++)
                    {
                        RequireValid((a[field.MonoRow + row] & field.Mask) == 0 && (b[field.StereoRow + row] & field.Mask) == 0,
                            "Static source pair field associations overlap");
                        a[field.MonoRow + row] |= field.Mask; b[field.StereoRow + row] |= field.Mask;
                    }
                }
                Require(firstPlan.Buffers.All(b => b.ReadableMasks != null && b.ReadableMasks.SequenceEqual(aMasks[b.Register]))
                    && secondPlan.Buffers.All(b => b.ReadableMasks != null && b.ReadableMasks.SequenceEqual(bMasks[b.Register])),
                    "Static source pair requires complete typed native field coverage");
                var firstProof = D3D11ProgramRetargeter.Convert(first, firstPlan);
                var secondProof = D3D11ProgramRetargeter.Convert(second, secondPlan);
                Require(firstProof.Success && firstProof.Program.SequenceEqual(first), "Static first source: " + string.Join("; ", firstProof.Diagnostics));
                Require(secondProof.Success && secondProof.Program.SequenceEqual(second), "Static second source: " + string.Join("; ", secondProof.Diagnostics));
                var firstSections = ParseContainer(first); var secondSections = ParseContainer(second);
                var firstCode = DxbcProgramModel.ShaderSection(firstSections); var secondCode = DxbcProgramModel.ShaderSection(secondSections);
                Require(firstSections.Where(s => s != firstCode).Select(s => s.Tag).SequenceEqual(secondSections.Where(s => s != secondCode).Select(s => s.Tag))
                    && firstSections.Where(s => s != firstCode).Zip(secondSections.Where(s => s != secondCode), (a, b) => a.Data.SequenceEqual(b.Data)).All(same => same),
                    "Static source pair changes signatures or opaque sections");
                var firstShader = DecodeShader(firstCode.Data); var secondShader = DecodeShader(secondCode.Data);
                Require(firstShader.Version == secondShader.Version, "Static source pair changes shader model");
                var left = firstShader.Instructions.Where(i => i.Opcode != DclCb).ToArray();
                var right = secondShader.Instructions.Where(i => i.Opcode != DclCb).ToArray();
                Require(left.Length == right.Length, "Static source pair changes non-buffer instruction count");
                for (int index = 0; index < left.Length; index++)
                {
                    var instruction = left[index]; var expected = (uint[])instruction.Words.Clone();
                    Require(instruction.Operands.All(o => o.Indices.All(i => i.Relative == null))
                        && right[index].Operands.All(o => o.Indices.All(i => i.Relative == null)),
                        "Static source pair excludes relative original addresses");
                    for (int operandIndex = 0; operandIndex < instruction.Operands.Length; operandIndex++)
                    {
                        var operand = instruction.Operands[operandIndex]; if (IsDeclaration(instruction.Opcode) || operand.Kind != Cb) continue;
                        int mask = D3D11ProgramRetargeter.ReadMask(instruction, operandIndex, firstPlan);
                        var matches = maps.Where(f => f.MonoRegister == operand.Indices[0].Immediate
                            && operand.Indices[1].Immediate >= f.MonoRow && operand.Indices[1].Immediate < f.MonoRow + f.Rows && (mask & f.Mask) != 0).ToArray();
                        Require(matches.Length != 0 && (mask & ~matches.Aggregate(0, (value, field) => value | field.Mask)) == 0,
                            "Static source pair read lacks complete field association");
                        var addresses = matches.Select(f => Tuple.Create(f.StereoRegister, f.StereoRow + operand.Indices[1].Immediate - f.MonoRow)).Distinct().ToArray();
                        Require(addresses.Length == 1, "Static source pair packed read maps to different addresses");
                        expected[operand.Indices[0].WordOffset] = (uint)addresses[0].Item1;
                        expected[operand.Indices[1].WordOffset] = (uint)addresses[0].Item2;
                    }
                    Require(expected.SequenceEqual(right[index].Words), "Static source pair changes words outside qualified native addresses");
                }
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error) { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }
    }
}
