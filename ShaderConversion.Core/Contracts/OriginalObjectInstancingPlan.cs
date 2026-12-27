using System;
using System.Collections.Generic;

namespace ShaderConversion.Core
{
    /// <summary>Exact four-byte numeric representations in the original object-instancing contract.</summary>
    public enum ObjectInstanceNumericType
    {
        /// <summary>IEEE 754 single-precision bits.</summary>
        Float32,
        /// <summary>Signed two's-complement Int32 bits.</summary>
        Int32,
        /// <summary>Unsigned UInt32 bits.</summary>
        UInt32
    }
    /// <summary>The two qualified dispatch modes for the original nonprocedural object-instance input.</summary>
    public enum OriginalObjectInstanceMode
    {
        /// <summary>Retain the original UInt32 instance input without adaptation.</summary>
        OriginalMono,
        /// <summary>Require physical input P = 2*V+E, with both original source eyes E=0,1 for each original input V.</summary>
        PairedStereo
    }

    /// <summary>A conditional contract for the measured two-element, interleaved object-matrix constant buffer.</summary>
    /// <remarks>This is not a StructuredBuffer or a native draw certificate. The caller must prove the original metadata,
    /// preserve every original buffer bit, and enforce the original draw domain before registration or dispatch.
    /// For every nonempty source sequence S..S+N-1, require B in {0,1}, S >= 0 and S+N-1 &lt;= 1-B using widened arithmetic.
    /// Zero instances execute no reads. Never infer N from the two-element metadata or the unread unity_InstanceCount lane.
    /// PairedStereo additionally requires shader-entry physical start 2*S and count 2*N without overflow, complete eye pairs,
    /// and exact original ordering, source eyes, resources, materials and mesh ownership. Native first-instance semantics are not inferred.
    /// Larger draws must reject, not clamp, truncate, split, reset offsets, or substitute object data.</remarks>
    public sealed class OriginalObjectInstancingPlan
    {
        /// <summary>Creates an immutable descriptor for scalar-x SV_InstanceID, scalar Int32 base at byte zero, and the exact object array.</summary>
        /// <exception cref="ArgumentOutOfRangeException">An input register, buffer register, or mode is outside the supported domain.</exception>
        /// <exception cref="ArgumentException">The base and object buffers share a register.</exception>
        public OriginalObjectInstancingPlan(int inputRegister, int baseBufferRegister, int objectBufferRegister, OriginalObjectInstanceMode mode)
        {
            if (inputRegister < 0 || inputRegister >= 16 || baseBufferRegister < 0 || baseBufferRegister >= 15
                || objectBufferRegister < 0 || objectBufferRegister >= 15
                || mode != OriginalObjectInstanceMode.OriginalMono && mode != OriginalObjectInstanceMode.PairedStereo)
                throw new ArgumentOutOfRangeException();
            if (baseBufferRegister == objectBufferRegister) throw new ArgumentException("Instance base and object buffers must be distinct");
            InputRegister = inputRegister; BaseBufferRegister = baseBufferRegister; ObjectBufferRegister = objectBufferRegister; Mode = mode;
        }
        /// <summary>Original genuine SV_InstanceID register. Core proves the UInt32 scalar-x signature, declaration and every executable use.</summary>
        public int InputRegister { get; }
        /// <summary>Original genuine instance input representation.</summary>
        public ObjectInstanceNumericType InputNumericType => ObjectInstanceNumericType.UInt32;
        /// <summary>Original base-field representation, preserved without a float cast.</summary>
        public ObjectInstanceNumericType BaseNumericType => ObjectInstanceNumericType.Int32;
        /// <summary>Exact representation of both original matrix members.</summary>
        public ObjectInstanceNumericType MatrixNumericType => ObjectInstanceNumericType.Float32;
        /// <summary>Original source/output dispatch relation. This does not authorize a native draw.</summary>
        public OriginalObjectInstanceMode Mode { get; }
        /// <summary>Required physical instances per original logical input.</summary>
        public int PhysicalInstancesPerLogicalInstance => Mode == OriginalObjectInstanceMode.PairedStereo ? 2 : 1;
        /// <summary>Right shift applied only to the paired physical input before the original base addition.</summary>
        public int LogicalInputShift => Mode == OriginalObjectInstanceMode.PairedStereo ? 1 : 0;
        /// <summary>Original Int32 unity_BaseInstanceID buffer register. Its only readable component is x at byte zero.</summary>
        public int BaseBufferRegister { get; }
        /// <summary>Original interleaved constant-buffer register, not a GPU structured-resource slot.</summary>
        public int ObjectBufferRegister { get; }
        /// <summary>Input component and base-buffer component, both x.</summary>
        public int Component => 0;
        /// <summary>Base-buffer field byte offset.</summary>
        public int BaseByteOffset => 0;
        /// <summary>Original base-buffer extent, including preserved unread bytes.</summary>
        public int BaseByteSize => 16;
        /// <summary>Inclusive unchanged signed Int32 base minimum.</summary>
        public int BaseMinimum => 0;
        /// <summary>Inclusive unchanged signed Int32 base maximum.</summary>
        public int BaseMaximum => 1;
        /// <summary>Largest permitted B+V, computed without overflow before applying the original UInt32 instructions.</summary>
        public int MaximumObjectIndex => 1;
        /// <summary>Original array byte offset.</summary>
        public int ArrayByteOffset => 0;
        /// <summary>Reported element count, not a native instance count or proof of larger flexible-array storage.</summary>
        public int ElementCount => 2;
        /// <summary>Byte stride between interleaved elements. Each contains two separate Float32 4x4 matrices.</summary>
        public int ElementStrideBytes => 128;
        /// <summary>Original object constant-buffer metadata extent. Preserve all bits, including unread lanes and the last row.</summary>
        public int ObjectByteSize => 256;
        /// <summary>Exact original declared prefix in sixteen-byte rows. Row 15 remains unread.</summary>
        public int DeclaredObjectRows => 15;
        /// <summary>Exact matrix member offsets relative to each element: ObjectToWorld then WorldToObject.</summary>
        public IReadOnlyList<int> MatrixByteOffsets { get; } = Array.AsReadOnly(new[] { 0, 64 });
        /// <summary>Each member is a non-array Float32 4x4 matrix, stored as four sixteen-byte columns.</summary>
        public int MatrixRows => 4;
        /// <summary>Matrix column width in Float32 components.</summary>
        public int MatrixColumns => 4;
        /// <summary>Readable lane masks in original row order. This never permits zeroing unreported original bits.</summary>
        public IReadOnlyList<int> ReadableMasks { get; } = Array.AsReadOnly(new[] { 15, 15, 15, 15, 7, 7, 7, 0, 15, 15, 15, 15, 7, 7, 7, 0 });

        /// <summary>Checks only the approved numeric relation between supplied original and physical shader-entry sequences.</summary>
        /// <remarks>All starts and counts are instance units. Arguments must describe actual shader-entry values, not guessed native draw arguments.
        /// True does not prove original buffer bits, native ownership, ordering, eye correspondence, targets or delivery and never grants runtime admission.</remarks>
        public bool ContainsDraw(int originalBase, uint originalFirst, uint originalCount, uint physicalFirst, uint physicalCount)
        {
            if (originalBase < BaseMinimum || originalBase > BaseMaximum) return false;
            if (originalCount != 0 && (ulong)originalFirst + originalCount - 1 > (ulong)(MaximumObjectIndex - originalBase)) return false;
            var factor = (uint)PhysicalInstancesPerLogicalInstance;
            return (ulong)originalFirst * factor == physicalFirst && (ulong)originalCount * factor == physicalCount;
        }
    }
}
