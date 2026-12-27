using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Caller-proved bindings for a bounded legacy MONO object-to-world/view-projection vertex program.</summary>
    /// <remarks>
    /// Prove the semantic names, types and offsets against both serialized metadata and the program envelope before use.
    /// The two buffers must contain only float4x4 unity_ObjectToWorld at byte 0 in UnityPerDraw (160 or 176 bytes),
    /// and float4x4 unity_MatrixVP at byte 272 in UnityPerFrame (368 bytes). Neither field is an array.
    /// Readable masks must describe exactly those four full rows in each buffer; all other rows are padding.
    /// This plan does not establish Unity variant selection or native buffer binding. Instances are immutable and shareable.
    /// </remarks>
    public sealed class MonoToSpiVertexPlan
    {
        /// <summary>Copies the source buffer descriptors. Conversion validates the exact bounded layout and distinct slots.</summary>
        /// <param name="buffers">Original declarations' metadata sizes and readable masks, in float4 rows.</param>
        /// <param name="objectToWorldBuffer">Original UnityPerDraw register, from 0 through 14; preserved in the output.</param>
        /// <param name="viewProjectionBuffer">Original UnityPerFrame register, from 0 through 14; repurposed for UnityStereoViewBuffer.</param>
        /// <exception cref="ArgumentNullException">The collection is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">A register is outside the supported range.</exception>
        public MonoToSpiVertexPlan(IEnumerable<ConstantBufferSlot> buffers, int objectToWorldBuffer, int viewProjectionBuffer)
        {
            if (objectToWorldBuffer < 0 || objectToWorldBuffer >= 15 || viewProjectionBuffer < 0 || viewProjectionBuffer >= 15)
                throw new ArgumentOutOfRangeException();
            Buffers = Array.AsReadOnly((buffers ?? throw new ArgumentNullException(nameof(buffers))).ToArray());
            ObjectToWorldBuffer = objectToWorldBuffer;
            ViewProjectionBuffer = viewProjectionBuffer;
        }

        /// <summary>Copied original metadata descriptors; no output buffer is added to this collection.</summary>
        public IReadOnlyList<ConstantBufferSlot> Buffers { get; }
        /// <summary>Unchanged native per-draw buffer register.</summary>
        public int ObjectToWorldBuffer { get; }
        /// <summary>Register whose MONO VP declaration and reads become per-eye VP.</summary>
        public int ViewProjectionBuffer { get; }
    }
}
