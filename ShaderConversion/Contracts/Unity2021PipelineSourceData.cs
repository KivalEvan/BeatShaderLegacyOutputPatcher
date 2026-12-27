using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;

namespace ShaderConversion
{
    /// <summary>Exact original player occurrence and complete, byte-preserving MONO/SPI pipeline evidence.</summary>
    /// <remarks>All original common/variant composition, native words, resources, stage selection, topology,
    /// viewports and scheduling remain required. This descriptor supplies no native producer or execution permission.</remarks>
    public sealed class Unity2021PipelineSourceData
    {
        internal Unity2021PipelineSourceData(string version, int program, int parameter, int bucket, int appended,
            OriginalSpiPipelineStagePlan plan, IEnumerable<Original2021SourceBuffer> buffers,
            IEnumerable<OriginalSpsSourceTexture> textures, IEnumerable<int> stages, IEnumerable<int> mono,
            IEnumerable<Unity2021PipelineSourceCohort> cohorts)
        {
            SourceUnityVersion = version; OriginalProgramIndex = program; OriginalParameterIndex = parameter;
            OriginalPlayerBucket = bucket; AppendedProgramIndex = appended; Plan = plan ?? throw new ArgumentNullException(nameof(plan));
            Buffers = Array.AsReadOnly(buffers.ToArray()); Textures = Array.AsReadOnly(textures.ToArray());
            OriginalPipelineStages = Array.AsReadOnly(stages.ToArray()); PairedMonoProgramIndices = Array.AsReadOnly(mono.ToArray());
            CompleteCohorts = Array.AsReadOnly(cohorts.ToArray());
        }
        /// <summary>Original serialized member Unity version.</summary>
        public string SourceUnityVersion { get; }
        /// <summary>Unchanged original SPI program-table index.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Exact unchanged variant-parameter entry index.</summary>
        public int OriginalParameterIndex { get; }
        /// <summary>Original collapsed player bucket.</summary>
        public int OriginalPlayerBucket { get; }
        /// <summary>Added compatibility program index; its original parameter association is unchanged.</summary>
        public int AppendedProgramIndex { get; }
        /// <summary>Exact actual stage and original native bindings.</summary>
        public OriginalSpiPipelineStagePlan Plan { get; }
        /// <summary>All original common/variant fields and both declared extents, including padding obligations.</summary>
        public IReadOnlyList<Original2021SourceBuffer> Buffers { get; }
        /// <summary>Original texture view dimensions, registers and sampler associations.</summary>
        public IReadOnlyList<OriginalSpsSourceTexture> Textures { get; }
        /// <summary>Full original stage order, with GS/HS/DS preserved where present.</summary>
        public IReadOnlyList<int> OriginalPipelineStages { get; }
        /// <summary>Every unambiguous original MONO occurrence with the same stage, model, bucket and features.</summary>
        public IReadOnlyList<int> PairedMonoProgramIndices { get; }
        /// <summary>Every fully proved compatible original SPI chain containing this occurrence.</summary>
        public IReadOnlyList<Unity2021PipelineSourceCohort> CompleteCohorts { get; }
        /// <summary>Always true; every original native word, including unread padding, remains required.</summary>
        public bool RequiresAllOriginalBufferBits => true;
        /// <summary>Always false; compiled pipeline evidence does not fulfill native execution obligations.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }

    /// <summary>One ordered complete original pipeline association, proved before adding compatibility selectors.</summary>
    public sealed class Unity2021PipelineSourceCohort
    {
        internal Unity2021PipelineSourceCohort(IEnumerable<int> programs, IEnumerable<int> parameters, int bucket)
        {
            OriginalProgramIndices = Array.AsReadOnly(programs.ToArray());
            OriginalParameterIndices = Array.AsReadOnly(parameters.ToArray()); OriginalPlayerBucket = bucket;
        }
        /// <summary>Exact program indices in OriginalPipelineStages order.</summary>
        public IReadOnlyList<int> OriginalProgramIndices { get; }
        /// <summary>Exact parameter indices in the same stage order.</summary>
        public IReadOnlyList<int> OriginalParameterIndices { get; }
        /// <summary>One common original collapsed bucket; cross-bucket chains are excluded.</summary>
        public int OriginalPlayerBucket { get; }
    }
}
