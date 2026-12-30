using System;
using System.Collections.Generic;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Use with a validated SPI stage pair and authenticated native matrices. The
    // caller resolves the returned yaw address and establishes camera containment.
    internal static class DxbcRigidShellProjection
    {
        private const int DotTwo = 15, SinCos = 77;
        private const int ConstantBufferRows = 4096;
        private enum Role { Unknown, PositionLane, RotatedLane, Instance, Eye, EyeOffset, Literal,
            Uniform, Sin, NegSin, Cos, ObjectColumn, ViewColumn, World, Clip }

        private readonly struct Scalar
        {
            internal readonly Role Role;
            internal readonly int Lane, Columns, Yaw, Uniform;
            internal Scalar(Role role, int lane = 0, int columns = 0, int yaw = 0, int uniform = 0)
            { Role = role; Lane = lane; Columns = columns; Yaw = yaw; Uniform = uniform; }
        }

        internal static (int Bank, int Row, int Lane)? RequireRigidPosition(byte[] vertex, byte[] pixel,
            int objectBank, int objectRow, int viewBank, int viewRow)
        {
            var vs = DxbcOriginalPipelineFormat.BorrowForValidation(vertex, 1);
            var ps = DxbcOriginalPipelineFormat.BorrowForValidation(pixel, 0);
            Require(!DxbcDepthOutput.Validate(ps.Shader, ps.Inputs, ps.Outputs), "Shell fragment overrides raster depth");
            foreach (var output in ps.Outputs)
                Require(!output.Name.StartsWith("SV_Depth", StringComparison.OrdinalIgnoreCase), "Shell fragment overrides raster depth");
            uint position = Find(vs.Inputs, p => p.Name.Equals("POSITION", StringComparison.OrdinalIgnoreCase) &&
                p.SemanticIndex == 0 && p.SystemValue == 0 && p.ComponentType == 3 && (p.Mask & 7) == 7);
            uint instance = Find(vs.Inputs, p => p.SystemValue == InstanceId && p.Mask == 1 && p.ComponentType == 1);
            uint clip = Find(vs.Outputs, p => p.SystemValue == Position && p.Mask == 15 && p.ComponentType == 3);
            Require(position != instance && objectBank != viewBank, "Shell native inputs alias");

            var temps = new Dictionary<uint, Scalar>(32);
            var pending = new (uint Key, Scalar Value)[8];
            var written = false;
            int operations = 0, yaw = -2, uniform = 0;
            foreach (var instruction in vs.Shader.Instructions)
            {
                if (IsDeclaration(instruction.Opcode)) continue;
                var operands = instruction.Operands;
                int opcode = instruction.Opcode, destinations = DxbcStructuredControlFlow.DestinationCount(opcode);
                bool writesPosition = false;
                for (int d = 0; d < destinations; d++)
                {
                    var destination = operands[d];
                    if (destination.Kind != Output) continue;
                    Require(IsRegister(destination, Output), "Shell vertex output has a dynamic destination");
                    writesPosition |= IsRegister(destination, Output, clip);
                }
                if (written) { Require(!writesPosition, "Shell clip position is written again"); continue; }
                Require(++operations <= 128, "Shell projection prefix exceeds its bound");
                Require(opcode is Mov or Add or Mul or Mad or And or Ishl or DotTwo or SinCos &&
                    (instruction.Words[0] & 0x80fff800u) == 0, "Shell has unsupported arithmetic or branching before projection");
                int count = 0;
                for (int d = 0; d < destinations; d++)
                {
                    var destination = operands[d];
                    if (destination.Kind == Null) continue;
                    Require(writesPosition ? destinations == 1 && IsRegister(destination, Output, clip) : IsRegister(destination, Temp),
                        "Shell prefix writes an unproved destination");
                    Require(destination.Selection == 0 && destination.Modifier == 0 &&
                        (!writesPosition || destination.Components == 15), "Shell projection needs ordinary masked writes and full clip output");
                    for (int lane = 0; lane < 4; lane++)
                    {
                        if ((destination.Components & 1 << lane) == 0) continue;
                        var a = Read(operands[destinations], lane);
                        var b = operands.Length > destinations + 1 ? Read(operands[destinations + 1], lane) : default;
                        var value = opcode switch
                        {
                            Mov => a,
                            Add => Sum(a, b),
                            Mul => Product(a, b),
                            Mad => Sum(Product(a, b), Read(operands[3], lane)),
                            And when a.Role == Role.Instance && b.Role == Role.Literal && b.Lane == 1 => new Scalar(Role.Eye),
                            Ishl when a.Role == Role.Eye && b.Role == Role.Literal && b.Lane == 2 => new Scalar(Role.EyeOffset),
                            SinCos when a.Role == Role.Uniform => new Scalar(d == 0 ? Role.Sin : Role.Cos,
                                yaw: operations * 4 + lane, uniform: a.Uniform),
                            DotTwo => Yaw(Read(operands[1], 0), Read(operands[1], 1), Read(operands[2], 0), Read(operands[2], 1)),
                            _ => default,
                        };
                        if (writesPosition)
                        {
                            Require(value.Role == Role.Clip && value.Lane == lane && value.Columns == 15 &&
                                (yaw == -2 || yaw == value.Yaw && uniform == value.Uniform),
                                "Shell position is not a rigid object and stereo VP transform");
                            yaw = value.Yaw;
                            uniform = value.Uniform;
                        }
                        else
                        {
                            uint key = destination.Indices[0].Immediate * 4 + (uint)lane;
                            for (int other = 0; other < count; other++)
                                Require(pending[other].Key != key, "Shell instruction has overlapping temporary writes");
                            pending[count++] = (key, value);
                        }
                    }
                }
                written = writesPosition;
                for (int i = 0; i < count; i++) temps[pending[i].Key] = pending[i].Value;
            }
            Require(written, "Missing proved shell clip position");
            return yaw > 0 ? (uniform / (ConstantBufferRows * 4), uniform / 4 % ConstantBufferRows, uniform % 4) : ((int, int, int)?)null;

            Scalar Read(Operand operand, int logicalLane)
            {
                if (operand.Kind != Immediate32 && operand.Selection is not (1 or 2)) return default;
                int lane = operand.Selection == 2 ? operand.Components : operand.Components >> (logicalLane * 2) & 3;
                Scalar value = default;
                if (operand.Kind == Immediate32 && operand.Literals.Length == 1)
                    value = new Scalar(Role.Literal, unchecked((int)operand.Literals[0]));
                else if (IsRegister(operand, Temp)) temps.TryGetValue(operand.Indices[0].Immediate * 4 + (uint)lane, out value);
                else if (IsRegister(operand, Input, position) && lane < 3)
                    value = new Scalar(Role.PositionLane, lane);
                else if (IsRegister(operand, Input, instance) && lane == 0)
                    value = new Scalar(Role.Instance);
                else if (operand.Kind == Cb && operand.Indices.Length == 2 && operand.Indices[0].Relative == null)
                {
                    var address = operand.Indices[1];
                    int bank = (int)operand.Indices[0].Immediate, row = (int)address.Immediate;
                    if (bank == objectBank && address.Relative == null && row >= objectRow && row < objectRow + 4)
                        value = new Scalar(Role.ObjectColumn, lane, 1 << (row - objectRow));
                    else if (bank == viewBank && row >= viewRow && row < viewRow + 4 && address.Relative != null &&
                        Read(address.Relative, 0).Role == Role.EyeOffset)
                        value = new Scalar(Role.ViewColumn, lane, 1 << (row - viewRow));
                    else if (address.Relative == null && (uint)bank < 15 && (uint)row < ConstantBufferRows)
                        value = new Scalar(Role.Uniform, uniform: (bank * ConstantBufferRows + row) * 4 + lane);
                }
                if (operand.Modifier == 0) return value;
                return operand.Modifier == 1 && value.Role == Role.Sin
                    ? new Scalar(Role.NegSin, yaw: value.Yaw, uniform: value.Uniform) : default;
            }
        }

        private static uint Find(SignatureElement[] signature, Predicate<SignatureElement> matches)
        {
            uint register = uint.MaxValue;
            foreach (var element in signature)
            {
                if (!matches(element)) continue;
                Require(register == uint.MaxValue, "Shell signature is ambiguous");
                register = element.Register;
            }
            Require(register != uint.MaxValue, "Shell signature lacks a required element");
            return register;
        }

        private static Scalar Yaw(Scalar a, Scalar b, Scalar x, Scalar z)
        {
            if (a.Yaw != b.Yaw || a.Uniform != b.Uniform || x.Role != Role.PositionLane || x.Lane != 0 || z.Role != Role.PositionLane || z.Lane != 2)
                return default;
            if (a.Role == Role.Cos && b.Role == Role.NegSin) return new Scalar(Role.RotatedLane, 0, yaw: a.Yaw, uniform: a.Uniform);
            if (a.Role == Role.Sin && b.Role == Role.Cos) return new Scalar(Role.RotatedLane, 2, yaw: a.Yaw, uniform: a.Uniform);
            return default;
        }

        private static Scalar Product(Scalar a, Scalar b)
        {
            if (b.Role is Role.ObjectColumn or Role.ViewColumn or Role.Uniform) (a, b) = (b, a);
            if (a.Role == Role.Uniform && b.Role == Role.Literal && (b.Lane & 0x7fffffff) <= 0x3f800000)
                return a;
            if (a.Role == Role.ObjectColumn && (b.Role is Role.PositionLane or Role.RotatedLane) && a.Columns == 1 << b.Lane)
                return new Scalar(Role.World, a.Lane, a.Columns, b.Lane == 1 ? -1 : b.Yaw, b.Uniform);
            if (a.Role == Role.ViewColumn && b.Role == Role.World && b.Columns == 15 && a.Columns == 1 << b.Lane)
                return new Scalar(Role.Clip, a.Lane, a.Columns, b.Yaw, b.Uniform);
            return default;
        }

        private static Scalar Sum(Scalar a, Scalar b)
        {
            if (a.Role == Role.ObjectColumn && a.Columns == 8) a = new Scalar(Role.World, a.Lane, 8, -1);
            if (b.Role == Role.ObjectColumn && b.Columns == 8) b = new Scalar(Role.World, b.Lane, 8, -1);
            if (a.Role == b.Role && a.Role is Role.World or Role.Clip && a.Lane == b.Lane &&
                (a.Columns & b.Columns) == 0 && (a.Yaw == -1 || b.Yaw == -1 || a.Yaw == b.Yaw && a.Uniform == b.Uniform))
                return new Scalar(a.Role, a.Lane, a.Columns | b.Columns, Math.Max(a.Yaw, b.Yaw), a.Yaw > 0 ? a.Uniform : b.Uniform);
            return default;
        }
    }
}
