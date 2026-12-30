using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;
using static ShaderConversion.Core.DxbcStructuredParticleFormat;

namespace ShaderConversion.Core
{
    // Preserve one original UInt32 index definition and every structured field read.
    internal static class DxbcProceduralParticleProof
    {
        internal static OriginalProceduralParticleInstancingPlan TransformPlan(byte[] bytes, int baseSlot, bool paired = false)
        {
            var sections = ParseContainer(bytes);
            var inputs = DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data);
            var outputs = DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data);
            var input = DxbcInstanceStageProof.Carrier(inputs, true);
            return new OriginalProceduralParticleInstancingPlan(baseSlot, (int)input.Register,
                outputs.Any(IsOrdinaryCarrier), paired);
        }

        internal static Instruction RequireReadable(Shader shader, ProgramRetargetingPlan plan,
            Dictionary<uint, Tuple<uint, bool>> declarations, Instruction carrier)
        {
            var particle = plan.ProceduralParticle;
            if (particle == null) return null;
            Require(plan.Stage == 1 && (shader.Version & 0xffffu) == 0x50u && plan.Textures.Count == 0 && plan.Samplers.Count == 0
                && plan.ObjectInstancing == null && plan.InstanceStage == null && plan.PerEyeScalarTail == null
                && plan.SignedScalarInputRanges.Count == 0 && plan.StereoInstancing == particle.PairedStereo,
                "Procedural particles require the exact vertex dispatch and structured-SRV plan");
            var metadata = plan.Buffers.SingleOrDefault(b => b.Register == particle.BaseBufferRegister);
            Require(metadata != null && metadata.Rows == 1 && metadata.ReadableMasks != null
                && metadata.ReadableMasks.SequenceEqual(new[] { 1 })
                && declarations.TryGetValue((uint)particle.BaseBufferRegister, out var info) && info.Item1 == 1 && !info.Item2,
                "Procedural particles require the original one-row Int32 scalar base declaration");
            Require(plan.StereoBuffer != particle.BaseBufferRegister && plan.EyeLocations.All(e => e.Register != particle.BaseBufferRegister),
                "Particle base overlaps an eye or stereo buffer");
            var structured = shader.Instructions.Where(i => i.Opcode == DclStructured).ToArray();
            Require(structured.Length == 1 && structured[0].Operands[0].Kind == Resource
                && structured[0].Operands[0].Words[0] == 0x00107000u && structured[0].Operands[0].Indices[0].Immediate == particle.ResourceRegister
                && structured[0].Suffix[0] == particle.ElementStrideBytes, "Procedural particles require the original t0 structured declaration and stride56");
            var body = shader.Instructions.Where(i => !IsDeclaration(i.Opcode)).ToArray();
            Require(body.Count(i => i.Opcode == Ret) == 1 && body.Last().Opcode == Ret
                && !body.Any(i => i.Opcode == 3 || i.Opcode == 18 || i.Opcode == 21 || i.Opcode == 22 || i.Opcode == 31 || i.Opcode == 48
                    || DxbcStructuredControlFlow.IsSwitchToken(i.Opcode)), "Procedural particle index proof requires the original acyclic instruction lifetime");
            var candidates = body.Where(i => i.Operands.Skip(DxbcStructuredControlFlow.DestinationCount(i.Opcode))
                .Any(o => o.Kind == Input && o.Indices.Last().Immediate == particle.InputRegister)).ToArray();
            Require(candidates.Length == (carrier == null ? 1 : 2), "Procedural particles require their exact original instance input uses");
            var add = candidates.SingleOrDefault(i => i != carrier);
            Require(add != null, "Procedural particles lack their original instance base addition");
            Require(add.Opcode == 30 && Scalar(add.Operands[0], Temp, null) && add.Operands[0].Selection == 0
                && (add.Operands[0].Components == 1 || particle.TransfersUnusedInstanceId && add.Operands[0].Components == 2)
                && Scalar(add.Operands[1], Input, (uint)particle.InputRegister) && ScalarX(add.Operands[1])
                && add.Operands[2].Kind == Cb && add.Operands[2].Modifier == 0 && ScalarX(add.Operands[2])
                && add.Operands[2].Indices.All(i => i.Relative == null) && add.Operands[2].Indices[0].Immediate == particle.BaseBufferRegister
                && add.Operands[2].Indices[1].Immediate == 0, "Particle index requires genuine scalar input plus unchanged original Int32 base bits");
            var register = add.Operands[0].Indices[0].Immediate;
            int indexMask = add.Operands[0].Components, indexComponent = indexMask == 1 ? 0 : 1;
            bool live = false; int baseReads = 0, inputReads = 0, loads = 0;
            var readWords = new HashSet<int>();
            foreach (var instruction in body)
            {
                foreach (var operand in instruction.Operands.SelectMany(o => o.Walk()))
                {
                    if (operand.Kind == Input && operand.Indices.Last().Immediate == particle.InputRegister)
                    { Require((instruction == add || instruction == carrier) && operand == instruction.Operands[1], "Unqualified extra particle instance read"); inputReads++; }
                    if (operand.Kind == Cb && operand.Indices[0].Immediate == particle.BaseBufferRegister)
                    { Require(instruction == add && operand == add.Operands[2], "Unqualified extra particle base read"); baseReads++; }
                    if (operand.Kind == Resource)
                        Require(instruction.Opcode == LoadStructured && operand == instruction.Operands[3], "Particle SRV may be consumed only by its original structured loads");
                }
                if (instruction.Opcode == LoadStructured)
                {
                    OperandStart(instruction.Words);
                    var destination = instruction.Operands[0]; var index = instruction.Operands[1];
                    var offset = instruction.Operands[2]; var resource = instruction.Operands[3];
                    Require(live && Scalar(index, Temp, register) && index.Selection == 2 && index.Components == indexComponent
                        && destination.Kind == Temp && destination.Selection == 0 && destination.Modifier == 0
                        && offset.Kind == Immediate32 && offset.Modifier == 0 && offset.Literals.Length == 1
                        && offset.Literals[0] % 4 == 0 && offset.Literals[0] < particle.ElementStrideBytes
                        && IsRegister(resource, Resource, (uint)particle.ResourceRegister) && resource.Modifier == 0
                        && resource.Selection == 1 && (resource.Words[0] & 3) == 2,
                        "Unqualified particle structured field/index operand");
                    for (int lane = 0; lane < 4; lane++)
                    {
                        if ((destination.Components & 1 << lane) == 0) continue;
                        var word = (int)offset.Literals[0] + 4 * (resource.Components >> (2 * lane) & 3);
                        Require(particle.ReadableWordOffsets.Contains(word), "Particle structured load consumes an unqualified field or crosses stride56");
                        readWords.Add(word);
                    }
                    loads++;
                }
                if (instruction == add) live = true;
                else if (instruction.Operands.Take(DxbcStructuredControlFlow.DestinationCount(instruction.Opcode))
                    .Any(o => IsRegister(o, Temp, register) && (o.Components & indexMask) != 0)) live = false;
            }
            Require(inputReads == (carrier == null ? 1 : 2) && baseReads == 1 && loads == (particle.TransformOnly || particle.ShadowCaster && !particle.AlphaBlend ? 4 : 5)
                && readWords.SetEquals(particle.ReadableWordOffsets), "Incomplete original particle index or structured field reads");
            if (!particle.TransformOnly) Require(body.Count(i => i.Opcode == Rcp) == (particle.ShadowCaster || particle.ReconstructForwardInverse ? 1 : 0)
                && body.Count(i => i.Opcode == Ubfe) == (particle.ShadowCaster ? 0 : 1), "Unqualified original particle inverse/color arithmetic cohort");
            return add;
        }

        internal static Instruction RequireCarrierWrite(Shader shader, SignatureElement[] outputs, ProgramRetargetingPlan plan)
        {
            var particle = plan.ProceduralParticle;
            if (particle == null || !particle.TransfersUnusedInstanceId) return null;
            var entries = outputs.Where(IsOrdinaryCarrier).ToArray();
            Require(plan.Stage == 1 && entries.Length == 1 && entries[0].SemanticIndex == 0
                && entries[0].ComponentType == 1 && entries[0].Mask == 1 && entries[0].UsedMask == 14 && entries[0].Register < 32,
                "Procedural ordinary carrier requires its exact written UInt32 scalar-x signature");
            uint register = entries[0].Register;
            var declarations = shader.Instructions.Where(i => IsDeclaration(i.Opcode) && i.Operands.Any(o => IsRegister(o, Output, register))).ToArray();
            Require(declarations.Length == 1 && declarations[0].Opcode == 101 && declarations[0].Words[0] == 0x03000065u
                && declarations[0].Operands[0].Selection == 0 && declarations[0].Operands[0].Components == 1,
                "Procedural ordinary carrier requires one original ordinary scalar output declaration");
            var uses = shader.Instructions.Where(i => !IsDeclaration(i.Opcode) && i.Operands.SelectMany(o => o.Walk()).Any(o => IsRegister(o, Output, register))).ToArray();
            Require(uses.Length == 1 && uses[0].Opcode == Mov && uses[0].Words[0] == 0x05000036u
                && Scalar(uses[0].Operands[0], Output, register) && uses[0].Operands[0].Selection == 0 && uses[0].Operands[0].Components == 1
                && Scalar(uses[0].Operands[1], Input, (uint)particle.InputRegister) && ScalarX(uses[0].Operands[1]),
                "Procedural ordinary carrier requires its original MOV from the genuine instance input");
            var written = DxbcAcyclicOutputProof.RequireWritten(shader);
            Require(written.TryGetValue(register, out int mask) && mask == 1,
                "Procedural ordinary carrier must be written at every original exit");
            return uses[0];
        }

        internal static void RequireUnusedConsumer(Shader shader, SignatureElement[] inputs)
        {
            var entries = inputs.Where(IsOrdinaryCarrier).ToArray();
            Require(entries.Length <= 1 && entries.All(e => e.SemanticIndex == 0 && e.ComponentType == 1
                && e.Mask == 1 && e.UsedMask == 0 && e.Register < 32),
                "Procedural ordinary carrier consumer must retain an unused UInt32 scalar-x signature");
            Require(entries.All(e => !shader.Instructions.Any(i => i.Operands.SelectMany(o => o.Walk()).Any(o => IsRegister(o, Input, e.Register)))),
                "Procedural ordinary carrier consumer must have no declaration, interpolation or executable read");
        }

        internal static bool IsOrdinaryCarrier(SignatureElement entry)
            => entry.SystemValue == 0 && entry.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase);

        private static bool Scalar(Operand operand, int kind, uint? register)
            => operand != null && IsRegister(operand, kind) && (!register.HasValue || operand.Indices[0].Immediate == register.Value) && operand.Modifier == 0;
    }
}
