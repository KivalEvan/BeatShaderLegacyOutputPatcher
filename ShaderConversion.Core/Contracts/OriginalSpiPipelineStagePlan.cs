using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Unchanged native bindings for one original MONO/SPI graphics-pipeline stage.</summary>
    /// <remarks>This is conditional offline evidence. The caller retains complete source draws, native bits and resources,
    /// consistent physical instance identity throughout each primitive/patch, and P=2*V+E for SPI. Two-element structures
    /// require widened B+V in 0..1. No input values, native execution, topology or runtime admission are supplied.</remarks>
    public sealed class OriginalSpiPipelineStagePlan
    {
        /// <summary>Copies complete original metadata. Stages are PS=0, VS=1, GS=2, HS=3 and DS=4.</summary>
        /// <param name="stage">Exact original DXBC stage.</param>
        /// <param name="stereo">True only for the original SPI selector.</param>
        /// <param name="buffers">Original row extents, declared field masks and optional two-element structure strides.</param>
        /// <param name="textures">Original unmodified resource dimensions.</param>
        /// <param name="samplers">Original sampler slots.</param>
        /// <param name="stereoBuffer">Original paired camera group register, or null.</param>
        /// <param name="stereoBanks">Identity mappings of the exact original two-eye matrix/vector fields.</param>
        /// <param name="baseBuffer">Original singleton Int32 base group register, or null.</param>
        /// <exception cref="ArgumentNullException">A collection is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Stage is outside 0..4.</exception>
        /// <exception cref="ArgumentException">Native metadata is ambiguous, incomplete or out of bounds.</exception>
        public OriginalSpiPipelineStagePlan(int stage, bool stereo, IEnumerable<Original2021Buffer> buffers,
            IEnumerable<TextureSlot> textures, IEnumerable<int> samplers, int? stereoBuffer,
            IEnumerable<StereoRowMapping> stereoBanks, int? baseBuffer)
            : this(stage, stereo, buffers, textures, samplers, stereoBuffer, stereoBanks, baseBuffer, null, 0) { }

        /// <summary>Copies the same native pipeline metadata with one original readonly vertex structured SRV.</summary>
        /// <remarks>Every load must retain B+V and its exact compiled stride/field footprint. Native view, capacity,
        /// source bits and original OOB behavior remain unfulfilled; no structured producer is supplied.</remarks>
        public OriginalSpiPipelineStagePlan(int stage, bool stereo, IEnumerable<Original2021Buffer> buffers,
            IEnumerable<TextureSlot> textures, IEnumerable<int> samplers, int? stereoBuffer,
            IEnumerable<StereoRowMapping> stereoBanks, int? baseBuffer, int? structuredBufferRegister, int structuredBufferByteStride)
        {
            if (stage < 0 || stage > 4 || structuredBufferRegister.HasValue && stage != 1) throw new ArgumentOutOfRangeException(nameof(stage));
            // The existing immutable binding contract has no stage-specific bytecode behavior.
            // Its constructor validates exact resource uniqueness, paired banks and native base ownership.
            var bindings = new Original2021StagePlan(stage == 0 ? 0 : 1, stereo, buffers, textures,
                samplers, stereoBuffer, stereoBanks, baseBuffer, structuredBufferRegister, structuredBufferByteStride);
            Stage = stage; Stereo = stereo; Buffers = bindings.Buffers; Textures = bindings.Textures;
            Samplers = bindings.Samplers; StereoBuffer = stereoBuffer; StereoBanks = bindings.StereoBanks;
            BaseBuffer = baseBuffer; StructuredBufferRegister = bindings.StructuredBufferRegister; StructuredBufferByteStride = bindings.StructuredBufferByteStride;
        }
        /// <summary>Exact original DXBC stage.</summary>
        public int Stage { get; }
        /// <summary>True only for original SPI; original MONO programs stay MONO.</summary>
        public bool Stereo { get; }
        /// <summary>Complete original native buffer extents and field occupancy.</summary>
        public IReadOnlyList<Original2021Buffer> Buffers { get; }
        /// <summary>Original native resource declarations, without aliases.</summary>
        public IReadOnlyList<TextureSlot> Textures { get; }
        /// <summary>Original native sampler slots.</summary>
        public IReadOnlyList<int> Samplers { get; }
        /// <summary>Original paired camera group register, or null.</summary>
        public int? StereoBuffer { get; }
        /// <summary>Unrelocated original paired field addresses.</summary>
        public IReadOnlyList<StereoRowMapping> StereoBanks { get; }
        /// <summary>Original native Int32 instance-base register, or null.</summary>
        public int? BaseBuffer { get; }
        /// <summary>Original readonly structured SRV register, or null. No native producer is supplied.</summary>
        public int? StructuredBufferRegister { get; }
        /// <summary>Exact retained declaration/load stride in bytes, or zero without a structured SRV.</summary>
        public int StructuredBufferByteStride { get; }
        /// <summary>Always false. Full-chain proof grants no native inputs or execution.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }
}
