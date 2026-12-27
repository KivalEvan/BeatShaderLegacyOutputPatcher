using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Complete original static player MONO metadata and fresh whole-buffer source-eye bank mappings.</summary>
    /// <remarks>Every bank contains all original left-draw words followed by all original right-draw words, including padding.
    /// Original declarations, source programs and metadata remain unchanged. This supplies no native data, viewport or draw permission.</remarks>
    public sealed class Unity2021MonoSourcePlan
    {
        /// <summary>Copies one complete mapping for each unchanged original constant buffer.</summary>
        /// <param name="source">Exact original MONO vertex or fragment metadata, without native instance or stereo mechanisms.</param>
        /// <param name="banks">Unique fresh target slots and complete native extents, at least the compiled source extents; source-slot replacement is excluded.
        /// The caller must authenticate any larger original common extent. Additional rows never gain readable words.</param>
        /// <exception cref="ArgumentNullException">A required collection or source is null.</exception>
        /// <exception cref="ArgumentException">Source mechanisms, bank coverage, extents or slots are inconsistent.</exception>
        public Unity2021MonoSourcePlan(Original2021StagePlan source, IEnumerable<MonoOriginalBufferBank> banks)
        {
            Source = source ?? throw new ArgumentNullException(nameof(source));
            Banks = Array.AsReadOnly((banks ?? throw new ArgumentNullException(nameof(banks))).ToArray());
            if (source.Stereo || source.StereoBuffer.HasValue || source.StereoBanks.Count != 0 || source.BaseBuffer.HasValue
                || source.StructuredBufferRegister.HasValue || source.Buffers.Any(buffer => buffer.ElementStrideRows != 0)
                || Banks.Count != source.Buffers.Count || Banks.Any(bank => bank == null)
                || Banks.Select(bank => bank.SourceRegister).Distinct().Count() != Banks.Count
                || Banks.Select(bank => bank.TargetRegister).Distinct().Count() != Banks.Count
                || Banks.Any(bank => source.Buffers.Any(buffer => buffer.Register == bank.TargetRegister)
                    || !source.Buffers.Any(buffer => buffer.Register == bank.SourceRegister && buffer.Rows <= bank.OriginalRows)))
                throw new ArgumentException("Player MONO source banks require complete original static metadata and unique fresh target slots");
        }
        /// <summary>Complete unchanged original source metadata.</summary>
        public Original2021StagePlan Source { get; }
        /// <summary>Copied complete source-eye bank associations; no values or producer are supplied.</summary>
        public IReadOnlyList<MonoOriginalBufferBank> Banks { get; }
        internal ProgramRetargetingPlan Bindings => new ProgramRetargetingPlan(Source.Stage,
            Source.Buffers.Select(buffer => new ConstantBufferSlot(buffer.Register,
                Banks.Single(bank => bank.SourceRegister == buffer.Register).OriginalRows,
                buffer.ReadableMasks.Concat(Enumerable.Repeat(0,
                    Banks.Single(bank => bank.SourceRegister == buffer.Register).OriginalRows - buffer.Rows)).ToArray())),
            Source.Textures, Source.Samplers, new BufferScalarLocation[0], null, new StereoRowMapping[0], stereoInstancing: false);
    }
}
