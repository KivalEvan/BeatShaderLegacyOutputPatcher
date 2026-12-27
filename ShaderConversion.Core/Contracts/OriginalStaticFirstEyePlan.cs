using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>A complete same-stage MONO/static-stereo VS or PS field-address proof, without source values or draw admission.</summary>
    /// <remarks>The caller must qualify complete native metadata, identical non-eye fields/resources and each original camera role.
    /// Both original plans and all field masks are retained. Only first-eye source reads gain the proved source eye: physical-instance parity in VS or its flat rasterizer layer in PS.</remarks>
    public sealed class OriginalStaticFirstEyePlan
    {
        /// <summary>Copies a complete, disjoint mapping of every declared source field, including both stereo elements.</summary>
        /// <param name="mono">Unchanged original MONO stage metadata.</param>
        /// <param name="stereo">Unchanged original static stereo stage metadata.</param>
        /// <param name="fields">Exact role-proved address associations. Eye strides are zero, one vector row or four matrix rows.</param>
        /// <exception cref="ArgumentNullException">A plan or mapping collection is null.</exception>
        /// <exception cref="ArgumentException">Plans or fields are incomplete, aliased, outside their extents or contain other instance mechanisms.</exception>
        public OriginalStaticFirstEyePlan(Original2021StagePlan mono, Original2021StagePlan stereo, IEnumerable<OriginalStaticFirstEyeField> fields)
        {
            Mono = mono ?? throw new ArgumentNullException(nameof(mono));
            Stereo = stereo ?? throw new ArgumentNullException(nameof(stereo));
            Fields = Array.AsReadOnly((fields ?? throw new ArgumentNullException(nameof(fields))).ToArray());
            bool Common(Original2021StagePlan p) => (p.Stage == 0 || p.Stage == 1) && !p.BaseBuffer.HasValue && p.Buffers.All(b => b.ElementStrideRows == 0);
            if (!Common(mono) || !Common(stereo) || mono.Stage != stereo.Stage || mono.Stereo || !stereo.Stereo || !stereo.StereoBuffer.HasValue
                || !mono.Textures.Select(t => Tuple.Create(t.Register, t.Dimension)).SequenceEqual(stereo.Textures.Select(t => Tuple.Create(t.Register, t.Dimension)))
                || !mono.Samplers.SequenceEqual(stereo.Samplers) || Fields.Count == 0 || Fields.Any(f => f == null))
                throw new ArgumentException("Static first-eye pair requires complete matching non-instance stage metadata and unchanged resources");
            var sourceMasks = mono.Buffers.ToDictionary(b => b.Register, b => new int[b.Rows]);
            var targetMasks = stereo.Buffers.ToDictionary(b => b.Register, b => new int[b.Rows]);
            foreach (var field in Fields)
            {
                if (!sourceMasks.TryGetValue(field.MonoRegister, out var source) || !targetMasks.TryGetValue(field.StereoRegister, out var target)
                    || (long)field.MonoRow + field.Rows > source.Length
                    || (long)field.StereoRow + field.Rows + field.EyeStrideRows > target.Length
                    || field.EyeStrideRows != 0 && (field.StereoRegister != stereo.StereoBuffer
                        || field.Rows != field.EyeStrideRows || !stereo.StereoBanks.Any(b => b.SourceRow == field.StereoRow && b.RowCount == 2 * field.Rows)))
                    throw new ArgumentException("Static first-eye field leaves its complete original native extent/bank");
                for (int row = 0; row < field.Rows; row++)
                {
                    Add(source, field.MonoRow + row, field.Mask);
                    Add(target, field.StereoRow + row, field.Mask);
                    if (field.EyeStrideRows != 0) Add(target, field.StereoRow + row + field.EyeStrideRows, field.Mask);
                }
            }
            if (!mono.Buffers.All(b => b.ReadableMasks.SequenceEqual(sourceMasks[b.Register]))
                || !stereo.Buffers.All(b => b.ReadableMasks.SequenceEqual(targetMasks[b.Register]))
                || mono.Stage == 1 && !Fields.Any(f => f.StereoRegister == stereo.StereoBuffer && f.StereoRow == 24 && f.Rows == 4 && f.EyeStrideRows == 4 && f.Mask == 15))
                throw new ArgumentException("Static first-eye pair requires complete field coverage and a vertex pair requires its full paired VP matrix");
        }
        private static void Add(int[] masks, int row, int mask)
        {
            if ((masks[row] & mask) != 0) throw new ArgumentException("Overlapping static first-eye field associations");
            masks[row] |= mask;
        }
        /// <summary>Exact unchanged MONO source layout.</summary>
        public Original2021StagePlan Mono { get; }
        /// <summary>Exact unchanged stereo source layout, also used by the corrected derivative.</summary>
        public Original2021StagePlan Stereo { get; }
        /// <summary>Complete source-role associations, never source values or provider permission.</summary>
        public IReadOnlyList<OriginalStaticFirstEyeField> Fields { get; }
    }

    /// <summary>One complete native field association in sixteen-byte rows and four-bit component masks.</summary>
    public sealed class OriginalStaticFirstEyeField
    {
        /// <summary>Creates an exact MONO-to-first-eye address mapping. Positive eye stride requires a complete two-element target field.</summary>
        /// <exception cref="ArgumentOutOfRangeException">An address, row count, mask or eye stride is invalid.</exception>
        public OriginalStaticFirstEyeField(int monoRegister, int monoRow, int stereoRegister, int stereoRow, int rows, int mask, int eyeStrideRows = 0)
        {
            if (monoRegister < 0 || monoRegister >= 15 || stereoRegister < 0 || stereoRegister >= 15 || monoRow < 0 || stereoRow < 0
                || rows < 1 || rows > 4096 || mask < 1 || mask > 15 || eyeStrideRows != 0 && eyeStrideRows != 1 && eyeStrideRows != 4)
                throw new ArgumentOutOfRangeException();
            MonoRegister = monoRegister; MonoRow = monoRow; StereoRegister = stereoRegister; StereoRow = stereoRow;
            Rows = rows; Mask = mask; EyeStrideRows = eyeStrideRows;
        }
        /// <summary>Original MONO cb register.</summary>
        public int MonoRegister { get; }
        /// <summary>Original MONO first row.</summary>
        public int MonoRow { get; }
        /// <summary>Original stereo cb register.</summary>
        public int StereoRegister { get; }
        /// <summary>Original stereo first-eye row.</summary>
        public int StereoRow { get; }
        /// <summary>Complete row count of one field element.</summary>
        public int Rows { get; }
        /// <summary>Defined components in each row; unread components remain untouched.</summary>
        public int Mask { get; }
        /// <summary>Zero for identical non-eye data; one or four for a proved paired vector or matrix.</summary>
        public int EyeStrideRows { get; }
    }
}
