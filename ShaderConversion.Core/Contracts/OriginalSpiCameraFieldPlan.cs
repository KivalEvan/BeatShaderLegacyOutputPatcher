using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Complete separate original fragment layouts and exact associations of canonical paired camera fields.</summary>
    /// <remarks>The caller must authenticate each native semantic, numeric type, dimensions and whole group extent.
    /// Both original resource contracts remain unchanged. These associations supply no values, provider, native draw or admission.</remarks>
    public sealed class OriginalSpiCameraFieldPlan
    {
        /// <summary>Copies disjoint canonical Float3 or Float4x4 camera associations while retaining both immutable original layouts.</summary>
        /// <param name="mono">Complete original MONO fragment metadata without dynamic object/base mechanisms or view-only bounds.</param>
        /// <param name="stereo">Complete original SPI fragment metadata with its original1088-byte paired group.</param>
        /// <param name="fields">One through eight typed canonical field associations; source and target extents/masks must be complete.</param>
        /// <exception cref="ArgumentNullException">A layout or field collection is null.</exception>
        /// <exception cref="ArgumentException">A field, stage, canonical offset, native extent, mask or bank association disagrees.</exception>
        public OriginalSpiCameraFieldPlan(Original2021StagePlan mono, Original2021StagePlan stereo, IEnumerable<OriginalStaticFirstEyeField> fields)
        {
            Mono = mono ?? throw new ArgumentNullException(nameof(mono));
            Stereo = stereo ?? throw new ArgumentNullException(nameof(stereo));
            Fields = Array.AsReadOnly((fields ?? throw new ArgumentNullException(nameof(fields))).ToArray());
            bool Original(Original2021StagePlan plan) => plan.Stage == 0 && !plan.BaseBuffer.HasValue
                && !plan.StructuredBufferRegister.HasValue && plan.Buffers.All(b => b.ElementStrideRows == 0 && !b.PreserveOriginalView);
            if (!Original(mono) || !Original(stereo) || mono.Stereo || !stereo.Stereo || !stereo.StereoBuffer.HasValue
                || Fields.Count < 1 || Fields.Count > 8 || Fields.Any(f => f == null)
                || Fields.Select(f => f.StereoRow).Distinct().Count() != Fields.Count)
                throw new ArgumentException("Camera fields require complete distinct original fragment associations");
            foreach (var field in Fields)
            {
                int sourceRow, sourceRows, rows, mask;
                if (field.StereoRow == 64) { sourceRow = 4; sourceRows = 9; rows = 1; mask = 7; }
                else
                {
                    int[] targets = { 0, 8, 16, 24, 32, 40, 56 }, sources = { 5, 9, 13, 17, 6, 10, 18 };
                    int index = Array.IndexOf(targets, field.StereoRow);
                    if (index < 0) throw new ArgumentException("Unqualified canonical paired camera matrix");
                    sourceRow = sources[index]; sourceRows = index < 4 ? 23 : 22; rows = 4; mask = 15;
                }
                var source = mono.Buffers.SingleOrDefault(b => b.Register == field.MonoRegister);
                var target = stereo.Buffers.SingleOrDefault(b => b.Register == field.StereoRegister);
                if (source == null || source.Rows != sourceRows || field.MonoRow != sourceRow
                    || target == null || target.Rows != 68 || stereo.StereoBuffer != field.StereoRegister
                    || field.Rows != rows || field.Mask != mask || field.EyeStrideRows != rows
                    || !Enumerable.Range(0, rows).All(row => source.ReadableMasks[sourceRow + row] == mask
                        && target.ReadableMasks[field.StereoRow + row] == mask && target.ReadableMasks[field.StereoRow + rows + row] == mask)
                    || !stereo.StereoBanks.Any(b => b.SourceRow == field.StereoRow && b.RowCount == 2 * rows && b.TargetRow == field.StereoRow))
                    throw new ArgumentException("Camera field differs from its exact original canonical source and paired native storage");
            }
        }
        /// <summary>Complete original MONO native metadata and resource contract.</summary>
        public Original2021StagePlan Mono { get; }
        /// <summary>Complete original SPI native metadata and separate resource contract.</summary>
        public Original2021StagePlan Stereo { get; }
        /// <summary>Exact canonical native field correspondences; no correspondence for other fields or resources is implied.</summary>
        public IReadOnlyList<OriginalStaticFirstEyeField> Fields { get; }
    }
}
