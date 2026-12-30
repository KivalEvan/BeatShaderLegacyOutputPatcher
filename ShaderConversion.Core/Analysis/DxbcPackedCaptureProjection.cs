using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Preserve the eye expression when the viewport is unchanged. For projected
    // screen reads, packed eye math (e.g. a manual clamp) would still confine
    // the sample to half the image. Only proved buffer addressing may remain.
    internal static class DxbcPackedCaptureProjection
    {
        internal static void RequireFullViewPixel(byte[] pixel, bool particle)
        {
            var view = DxbcOriginalPipelineFormat.Parse(pixel, 0);
            RequireFullViewPixel(view.Inputs);
            if (particle) DxbcProceduralParticleProof.RequireUnusedConsumer(view.Shader, view.Inputs);
        }

        private static void RequireFullViewPixel(SignatureElement[] inputs)
            => Require(!inputs.Any(i => i.SystemValue == Position && (i.UsedMask & 3) != 0),
                "Packed screen pixels read raster XY");

        internal static void Validate(Shader shader, SignatureElement[] inputs, SignatureElement[] outputs, ProgramRetargetingPlan plan, DxbcStructuredControlFlow flow)
        {
            // A depth-only pixel has a separate linked XY/W proof, including its
            // authored per-eye bias. No packed viewport buffer exists in this stage.
            bool depth = plan.Stage == 0 && plan.StereoBuffer == null && plan.Textures.Count == 1 && plan.Textures[0].StereoArray;
            Require(plan.EyeLocations.Count == 1 && (plan.StereoBuffer.HasValue || depth) && plan.ForwardEye &&
                plan.Stage is 0 or 1 && plan.StereoInstancing && plan.EyeLocations[0].Row == 0 &&
                plan.EyeLocations[0].Component == 0 && plan.Buffers.Any(cb => cb.Register == plan.EyeLocations[0].Register && cb.Rows == 1),
                "Packed projection requires a dedicated eye scalar");
            if (!depth && (plan.StereoRows.Any(bank => bank.IdentityScaleOffset) || plan.Textures.Any(t => t.StereoArray)))
                RequireAddressOnly(shader, plan, flow);
            if (plan.Stage == 0)
            {
                RequireFullViewPixel(inputs);
                Require(plan.Textures.Count(t => t.StereoArray) <= 1 && !plan.StereoRows.Any(r => r.IdentityScaleOffset) &&
                    !inputs.Any(i => i.SystemValue == 0 && i.ComponentType == 1 && i.UsedMask != 0),
                    "Unexpected packed pixel varying or resource");
                return;
            }
            Require(outputs.Count(e => e.SystemValue == Position && e.Mask == 15) == 1 && !plan.Textures.Any(t => t.StereoArray),
                "Missing projected position");
            if (plan.StereoRows.Any(r => r.IdentityScaleOffset))
                RequireProjection(shader, plan, inputs, outputs.First(e => e.SystemValue == Position).Register);
        }

        // Follow each scalar definition until its lane is killed, including both
        // sides of a branch. Ordinary data reads would retain packed-eye math.
        // The addressing proof checks the remaining relative CB reads separately.
        private static void RequireAddressOnly(Shader shader, ProgramRetargetingPlan plan, DxbcStructuredControlFlow flow)
        {
            var code = shader.Instructions;
            var marks = new int[code.Length];
            var pending = new Stack<int>();
            int work = 0;
            for (int index = 0; index < code.Length; ++index)
            {
                var i = code[index];
                if (IsDeclaration(i.Opcode)) continue;
                for (int j = DxbcStructuredControlFlow.DestinationCount(i.Opcode); j < i.Operands.Length; ++j)
                {
                    var a = i.Operands[j];
                    if (a.Kind != Cb || a.Indices[0].Immediate != plan.EyeLocations[0].Register) continue;
                    var dst = i.Operands[0];
                    Require(j == 1 && (i.Opcode == Mov || i.Opcode == Ishl && i.Operands[2].Kind == Immediate32) &&
                        (i.Words[0] & 0x00fff800u) == 0 && IsRegister(dst, Temp) && a.Modifier == 0 &&
                        dst.Components is 1 or 2 or 4 or 8 && D3D11ProgramRetargeter.ReadMask(i, j, plan) == 1,
                        "Unexpected packed eye operation");
                    uint reg = dst.Indices[0].Immediate;
                    pending.Push(index + 1);
                    while (pending.Count != 0)
                    {
                        int k = pending.Pop();
                        if (k == code.Length || marks[k] == index + 1) continue;
                        marks[k] = index + 1;
                        RequireLimit(++work <= 1_000_000, "Packed eye use limit");
                        var use = code[k];
                        int writes = DxbcStructuredControlFlow.DestinationCount(use.Opcode);
                        for (int a1 = writes; a1 < use.Operands.Length; ++a1)
                            if (IsRegister(use.Operands[a1], Temp, reg))
                                Require((D3D11ProgramRetargeter.ReadMask(use, a1, plan) & dst.Components) == 0,
                                    "Packed eye used outside a buffer address");
                        bool kill = false;
                        for (int d = 0; d < writes; ++d)
                            kill |= IsRegister(use.Operands[d], Temp, reg) && (use.Operands[d].Components & dst.Components) != 0;
                        if (!kill) foreach (int next in flow.Successors[k]) pending.Push(next);
                    }
                }
            }
        }

        // UnityCG.TransformStereoScreenSpaceTex(uv, w): xy * scale.xy + scale.zw * w.
        // The same W must reach the clip position or the projected varying. Some
        // shaders project an object center, and may copy that W before the multiply.
        private static void RequireProjection(Shader shader, ProgramRetargetingPlan plan, SignatureElement[] inputs, uint position)
        {
            uint? offset = null, copied = null;
            int first = -1, second = -1, live = 0, copyMask = 0;
            uint projected = 0, forwarded = 0;
            Operand w = null;
            static bool Pair(Operand src, int lo, int hi, int x, int y) => src.Selection == 1 && src.Modifier == 0 &&
                (src.Components >> (lo * 2) & 3) == x && (src.Components >> (hi * 2) & 3) == y;
            foreach (var i in shader.Instructions)
            {
                if (IsDeclaration(i.Opcode) || i.Opcode == Ret) continue;
                var op = i.Operands;
                Require(DxbcStructuredControlFlow.DestinationCount(i.Opcode) == 1,
                    "Packed projection requires straight-line vertex arithmetic");
                var dst = op[0];
                if (dst.Kind == Output)
                {
                    Require(IsRegister(dst, Output) && dst.Indices[0].Immediate < 32, "Unexpected projection output");
                    if ((dst.Components & 3) != 0)
                    {
                        uint replaced = 1u << (int)dst.Indices[0].Immediate;
                        projected &= ~replaced;
                        forwarded &= ~replaced;
                    }
                }
                bool transform = false, multiply = false;
                for (int j = 1; j < op.Length; ++j)
                {
                    var src = op[j];
                    if (src.Kind != Cb || src.Indices[0].Immediate != plan.StereoBuffer || src.Indices[1].Immediate < 66) continue;
                    Require((i.Words[0] & 0x00fff800u) == 0 && j == 2, "Non-projective stereo operation");
                    if (i.Opcode == Mul && !offset.HasValue && IsRegister(dst, Temp))
                    {
                        for (int lane = 0; lane < 4; lane++)
                            if ((dst.Components & 1 << lane) != 0)
                            {
                                if (first < 0) first = lane;
                                else if (second < 0) second = lane;
                                else Require(false, "Unexpected stereo offset width");
                            }
                        w = op[1];
                        multiply = second >= 0 && Pair(src, first, second, 2, 3) && w.Modifier == 0 &&
                            D3D11ProgramRetargeter.ReadMask(i, 1, plan) == 8 && (IsRegister(w, Temp) || IsRegister(w, Input) &&
                            inputs.Any(a => a.Register == w.Indices[0].Immediate && a.Name.Equals("POSITION", StringComparison.OrdinalIgnoreCase)));
                    }
                    transform = i.Opcode == Mad && live != 0 && live == ((1 << first) | (1 << second)) &&
                        dst.Components == 3 && Pair(src, 0, 1, 0, 1) &&
                        (dst.Kind == Output || dst.Kind == Temp && !copied.HasValue) && op[1].Kind == Temp &&
                        IsRegister(op[3], Temp, offset) && Pair(op[3], 0, 1, first, second);
                    Require(multiply || transform, "Unexpected stereo scale/offset consumer");
                    if (transform && dst.Kind == Output) projected |= 1u << (int)dst.Indices[0].Immediate;
                }
                if (live != 0 || copyMask != 0)
                {
                    for (int j = 1; j < op.Length; ++j)
                    {
                        var src = op[j];
                        if (live != 0 && !(transform && j == 3) && IsRegister(src, Temp, offset))
                            Require((D3D11ProgramRetargeter.ReadMask(i, j, plan) & live) == 0, "Stereo offset has another consumer");
                        if (copyMask != 0 && IsRegister(src, Temp, copied) && (D3D11ProgramRetargeter.ReadMask(i, j, plan) & copyMask) != 0)
                        {
                            Require(i.Opcode == Mov && dst.Kind == Output && (dst.Components & 3) == 3 && copyMask == 3 &&
                                Pair(src, 0, 1, 0, 1) && (i.Words[0] & 0x00fff800u) == 0, "Packed projection has another consumer");
                            forwarded |= 1u << (int)dst.Indices[0].Immediate;
                        }
                        foreach (var index in src.Indices)
                            if (index.Relative != null)
                            {
                                if (live != 0 && IsRegister(index.Relative, Temp, offset))
                                    Require(index.Relative.Selection == 2 && (live & 1 << index.Relative.Components) == 0,
                                        "Stereo offset controls an address");
                                if (copyMask != 0 && IsRegister(index.Relative, Temp, copied))
                                    Require(index.Relative.Selection == 2 && (copyMask & 1 << index.Relative.Components) == 0,
                                        "Projected position controls an address");
                            }
                    }
                    if (live != 0 && IsRegister(dst, Temp, offset)) live &= ~dst.Components;
                    if (copyMask != 0 && IsRegister(dst, Temp, copied)) copyMask &= ~dst.Components;
                }
                if (multiply) { offset = dst.Indices[0].Immediate; live = dst.Components; }
                if (transform && dst.Kind == Temp) { copied = dst.Indices[0].Immediate; copyMask = 3; }
            }
            Require(projected != 0 && (!copied.HasValue || forwarded != 0) && w != null,
                "No complete projected vertex varying");
            uint matches = 0;
            bool found = false, expired = false;
            foreach (var i in shader.Instructions)
            {
                if (IsDeclaration(i.Opcode) || i.Opcode == Ret) continue;
                var dst = i.Operands[0];
                if (i.Operands.Length > 1 && i.Operands[1] == w) found = true;
                if ((dst.Components & 8) == 0) continue;
                if (IsRegister(dst, Output))
                {
                    uint bit = 1u << (int)dst.Indices[0].Immediate;
                    matches &= ~bit;
                    if (!expired && i.Opcode == Mov && (i.Words[0] & 0x00fff800u) == 0)
                    {
                        var src = i.Operands[1];
                        if (IsRegister(src, w.Kind, w.Indices[0].Immediate) && src.Modifier == 0 &&
                            (src.Selection == 2 && src.Components == 3 || src.Selection == 1 && (src.Components >> 6 & 3) == 3))
                            matches |= bit;
                    }
                }
                if (w.Kind == Temp && IsRegister(dst, Temp, w.Indices[0].Immediate))
                {
                    if (found) expired = true;
                    else matches = 0;
                }
            }
            Require(position < 32 && (matches & (projected | 1u << (int)position)) != 0, "Projected clip W does not reach an output");
        }
    }
}
