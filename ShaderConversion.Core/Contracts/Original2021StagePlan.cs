using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Original 2021 native buffer fields and a conditional two-element source array, without a producer.</summary>
    public sealed class Original2021Buffer
    {
        /// <summary>Copies original row masks. A positive element stride describes exactly two unchanged source elements.</summary>
        /// <exception cref="ArgumentNullException">Readable masks are null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">A register, extent, mask or two-element stride is invalid.</exception>
        public Original2021Buffer(int register, int rows, IEnumerable<int> readableMasks, int elementStrideRows = 0)
            : this(register, rows, readableMasks, elementStrideRows, false) { }

        /// <summary>Copies original row metadata with an explicit unchanged native buffer-view preservation obligation.</summary>
        /// <param name="register">Unchanged constant-buffer slot in 0..14.</param>
        /// <param name="rows">Original nominal layout extent in sixteen-byte rows.</param>
        /// <param name="readableMasks">Declared field lanes for every nominal row; copied and not retained.</param>
        /// <param name="elementStrideRows">Two-element instance stride, or zero for an ordinary group.</param>
        /// <param name="preserveOriginalView">Allows unproved ordinary relative reads only by retaining their exact original view and address behavior.</param>
        /// <remarks>This does not establish bounds or supply a view. The original resource identity, visible origin/extent,
        /// all accessible bits including padding, binding/null state, producer timing and draw lifetime remain unfulfilled.
        /// Relocated, repacked, duplicated camera and instance buffers cannot use this contract.</remarks>
        /// <exception cref="ArgumentNullException">Readable masks are null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Metadata is invalid or a preservation view is combined with an instance stride.</exception>
        public Original2021Buffer(int register, int rows, IEnumerable<int> readableMasks, int elementStrideRows, bool preserveOriginalView)
        {
            var masks = (readableMasks ?? throw new ArgumentNullException(nameof(readableMasks))).ToArray();
            if (register < 0 || register >= 15 || rows < 1 || rows > 4096 || masks.Length != rows || masks.Any(m => m < 0 || m > 15)
                || elementStrideRows < 0 || elementStrideRows > 2048 || elementStrideRows != 0 && rows != 2 * elementStrideRows
                || preserveOriginalView && elementStrideRows != 0)
                throw new ArgumentOutOfRangeException();
            Register = register; Rows = rows; ReadableMasks = Array.AsReadOnly(masks); ElementStrideRows = elementStrideRows;
            PreserveOriginalView = preserveOriginalView;
        }
        /// <summary>Unchanged cb register.</summary>
        public int Register { get; }
        /// <summary>Whole original variant extent in sixteen-byte rows, including unread padding.</summary>
        public int Rows { get; }
        /// <summary>Declared source fields; zero never authorizes replacing padding.</summary>
        public IReadOnlyList<int> ReadableMasks { get; }
        /// <summary>Original two-element structure stride, or zero for a non-instance group.</summary>
        public int ElementStrideRows { get; }
        /// <summary>Permits exact original-view preservation, without claiming a bounded field read or native admission.</summary>
        /// <remarks>Only actually used preservation reads create additional report obligations. The default is false.</remarks>
        public bool PreserveOriginalView { get; }
    }

    /// <summary>Metadata-bound validation for byte-identical original MONO or SPI VS/PS programs, including an optional readonly structured source.</summary>
    /// <remarks>SPI retains original physical P=2*V+E, E in {0,1}; no new draw relation or host input is inferred.
    /// Two-element arrays require B in {0,1}, complete SPI pairs, and B+V at most one using widened arithmetic.
    /// Native shader-entry start/count, every source bit and view, selection and same-eye delivery remain unfulfilled.</remarks>
    public sealed class Original2021StagePlan
    {
        /// <summary>Copies original metadata. Stereo mappings describe original paired fields and must have identical source/target addresses.</summary>
        /// <exception cref="ArgumentNullException">A metadata collection is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Stage or optional register is outside its range.</exception>
        /// <exception cref="ArgumentException">Metadata is duplicated, aliased, incomplete or outside its source extent.</exception>
        public Original2021StagePlan(int stage, bool stereo, IEnumerable<Original2021Buffer> buffers,
            IEnumerable<TextureSlot> textures, IEnumerable<int> samplers, int? stereoBuffer,
            IEnumerable<StereoRowMapping> stereoBanks, int? baseBuffer)
            : this(stage, stereo, buffers, textures, samplers, stereoBuffer, stereoBanks, baseBuffer, null) { }

        /// <summary>Copies the same original fields with an optional original readonly stride56 structured SRV.</summary>
        /// <remarks>The structured path requires a vertex scalar base and no two-element CB arrays. Core proves each structured
        /// load uses the original logical instance plus unchanged base bits. Native SRV identity, capacity, every record bit,
        /// modulo-UInt32 base arithmetic and OOB behavior remain obligations; no particle producer or capacity is inferred.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">A stage or register is outside its range.</exception>
        /// <exception cref="ArgumentNullException">A metadata collection is null.</exception>
        /// <exception cref="ArgumentException">Bindings overlap or the original base/resource contract is incomplete.</exception>
        public Original2021StagePlan(int stage, bool stereo, IEnumerable<Original2021Buffer> buffers,
            IEnumerable<TextureSlot> textures, IEnumerable<int> samplers, int? stereoBuffer,
            IEnumerable<StereoRowMapping> stereoBanks, int? baseBuffer, int? structuredBufferRegister)
            : this(stage, stereo, buffers, textures, samplers, stereoBuffer, stereoBanks, baseBuffer,
                  structuredBufferRegister, structuredBufferRegister.HasValue ? 56 : 0) { }

        /// <summary>Copies original metadata with the readonly structured declaration's actual byte stride.</summary>
        /// <param name="stage">Original stage: 1 vertex or 0 pixel.</param>
        /// <param name="stereo">Whether the original selector uses SPI shader-entry units.</param>
        /// <param name="buffers">Complete unchanged constant-buffer metadata.</param>
        /// <param name="textures">Complete unchanged texture metadata, excluding the separate structured SRV.</param>
        /// <param name="samplers">Complete unchanged sampler registers.</param>
        /// <param name="stereoBuffer">Original paired constant-buffer register, or null.</param>
        /// <param name="stereoBanks">Original paired field addresses, retained exactly.</param>
        /// <param name="baseBuffer">Original scalar Int32 base register, or null when uninstanced.</param>
        /// <param name="structuredBufferRegister">Original readonly structured SRV register, or null.</param>
        /// <param name="structuredBufferByteStride">Exact compiled declaration stride, aligned in 4..2048; zero when there is no structured SRV.</param>
        /// <exception cref="ArgumentOutOfRangeException">A stage, register or stride is invalid.</exception>
        /// <exception cref="ArgumentNullException">A metadata collection is null.</exception>
        /// <exception cref="ArgumentException">Metadata aliases or lacks the exact base/resource association.</exception>
        /// <remarks>Core independently checks declaration/load-extension agreement and every static load footprint against this stride.
        /// Native record bits, resource view/capacity/OOB behavior and dispatch remain unfulfilled; this supplies no producer.</remarks>
        public Original2021StagePlan(int stage, bool stereo, IEnumerable<Original2021Buffer> buffers,
            IEnumerable<TextureSlot> textures, IEnumerable<int> samplers, int? stereoBuffer,
            IEnumerable<StereoRowMapping> stereoBanks, int? baseBuffer, int? structuredBufferRegister, int structuredBufferByteStride)
        {
            if (structuredBufferRegister.HasValue
                ? structuredBufferByteStride < 4 || structuredBufferByteStride > 2048 || structuredBufferByteStride % 4 != 0
                : structuredBufferByteStride != 0) throw new ArgumentOutOfRangeException(nameof(structuredBufferByteStride));
            StructuredBufferByteStride = structuredBufferByteStride;
            if (structuredBufferRegister.HasValue && (structuredBufferRegister < 0 || structuredBufferRegister >= 128))
                throw new ArgumentOutOfRangeException(nameof(structuredBufferRegister));
            StructuredBufferRegister = structuredBufferRegister;
            if (stage != 0 && stage != 1 || stereoBuffer.HasValue && (stereoBuffer < 0 || stereoBuffer >= 15)
                || baseBuffer.HasValue && (baseBuffer < 0 || baseBuffer >= 15)) throw new ArgumentOutOfRangeException();
            Stage = stage; Stereo = stereo;
            Buffers = Array.AsReadOnly((buffers ?? throw new ArgumentNullException(nameof(buffers))).ToArray());
            Textures = Array.AsReadOnly((textures ?? throw new ArgumentNullException(nameof(textures))).ToArray());
            Samplers = Array.AsReadOnly((samplers ?? throw new ArgumentNullException(nameof(samplers))).ToArray());
            StereoBanks = Array.AsReadOnly((stereoBanks ?? throw new ArgumentNullException(nameof(stereoBanks))).ToArray());
            StereoBuffer = stereoBuffer; BaseBuffer = baseBuffer;
            if (Buffers.Any(b => b == null) || Buffers.Select(b => b.Register).Distinct().Count() != Buffers.Count
                || Textures.Any(t => t == null || t.StereoArray) || Textures.Select(t => t.Register).Distinct().Count() != Textures.Count
                || Samplers.Any(s => s < 0 || s >= 16) || Samplers.Distinct().Count() != Samplers.Count
                || StereoBanks.Any(b => b == null || b.IdentityScaleOffset || b.SourceRow != b.TargetRow || b.RowCount != 2 && b.RowCount != 8)
                || !stereo && (stereoBuffer.HasValue || StereoBanks.Count != 0)
                || stereoBuffer.HasValue != (StereoBanks.Count != 0)
                || baseBuffer.HasValue != (Buffers.Any(b => b.ElementStrideRows != 0) || structuredBufferRegister.HasValue)
                || structuredBufferRegister.HasValue && (stage != 1 || Buffers.Any(b => b.ElementStrideRows != 0)
                    || Textures.Any(t => t.Register == structuredBufferRegister))
                || baseBuffer == stereoBuffer && baseBuffer.HasValue
                || Buffers.Any(b => b.PreserveOriginalView && (b.Register == stereoBuffer || b.Register == baseBuffer))
                || stereoBuffer.HasValue && (!Buffers.Any(b => b.Register == stereoBuffer) || StereoBanks.Any(bank =>
                    (long)bank.SourceRow + bank.RowCount > Buffers.Single(b => b.Register == stereoBuffer).Rows))
                || StereoBanks.SelectMany(bank => Enumerable.Range(bank.SourceRow, bank.RowCount)).Distinct().Count()
                    != StereoBanks.Sum(bank => bank.RowCount)
                || baseBuffer.HasValue && !Buffers.Any(b => b.Register == baseBuffer && b.Rows == 1
                    && b.ElementStrideRows == 0 && b.ReadableMasks.SequenceEqual(new[] { 1 }))) throw new ArgumentException("Invalid original source stage metadata");
        }
        /// <summary>Original stage: 1 vertex or 0 pixel.</summary>
        public int Stage { get; }
        /// <summary>True only for an original SPI selector; no MONO program is adapted.</summary>
        public bool Stereo { get; }
        /// <summary>Every composed original variant buffer extent, field read mask and two-element stride.</summary>
        public IReadOnlyList<Original2021Buffer> Buffers { get; }
        /// <summary>Every original resource declaration, without aliases or a producer.</summary>
        public IReadOnlyList<TextureSlot> Textures { get; }
        /// <summary>Original declared sampler registers.</summary>
        public IReadOnlyList<int> Samplers { get; }
        /// <summary>Original paired stereo group register, or null when the stage reads no stereo fields.</summary>
        public int? StereoBuffer { get; }
        /// <summary>Original paired matrix/vector addresses; source and target remain identical.</summary>
        public IReadOnlyList<StereoRowMapping> StereoBanks { get; }
        /// <summary>Original scalar Int32 base register for two-element CB structures or the readonly structured SRV, or null.</summary>
        public int? BaseBuffer { get; }
        /// <summary>Original readonly SM5 structured SRV, or null. Its complete native resource remains unfulfilled.</summary>
        public int? StructuredBufferRegister { get; }
        /// <summary>Exact byte stride of the original structured declaration and all its load extensions, or zero when absent.</summary>
        public int StructuredBufferByteStride { get; }
        /// <summary>Checks supplied original shader-entry units only; true never grants draw permission or certifies native first-instance semantics.</summary>
        /// <param name="originalBase">Unchanged original Int32 base word; two-element CB arrays require zero or one. Structured SRV base bits remain unrestricted here.</param>
        /// <param name="first">Original shader-entry start in source MONO/SPI units, not a native API StartInstanceLocation assertion.</param>
        /// <param name="count">Original shader-entry count. SPI starts and counts must be even.</param>
        /// <returns>False for incomplete pairs, entry-sequence overflow, invalid two-element source base or any two-element address outside its original capacity.
        /// For a structured SRV, true checks only complete representable shader-entry pairs; native base addition, view capacity and OOB behavior require separate proof.</returns>
        public bool ContainsDraw(int originalBase, uint first, uint count)
        {
            if (!StructuredBufferRegister.HasValue && BaseBuffer.HasValue && (originalBase < 0 || originalBase > 1)) return false;
            if (Stereo && (first % 2 != 0 || count % 2 != 0)) return false;
            if (count == 0) return true;
            ulong last = (ulong)first + count - 1;
            return last <= uint.MaxValue && (StructuredBufferRegister.HasValue || !BaseBuffer.HasValue
                || (Stereo ? last >> 1 : last) <= (ulong)(1 - originalBase));
        }
    }
}
