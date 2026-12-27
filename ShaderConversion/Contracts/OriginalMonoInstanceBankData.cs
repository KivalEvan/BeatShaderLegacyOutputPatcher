using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;

namespace ShaderConversion
{
    /// <summary>Unfulfilled exact original MONO data and one complete per-eye native group bank for a retained source stage.</summary>
    public sealed class OriginalMonoInstanceBankData
    {
        internal OriginalMonoInstanceBankData(int original, int stage, OriginalInstanceStagePlan instance,
            IReadOnlyList<OriginalSpsSourceBuffer> buffers, IReadOnlyList<OriginalInstanceSourceArray> arrays,
            IReadOnlyList<OriginalSpsSourceTexture> textures, IReadOnlyList<int> linked, MonoOriginalBufferBank bank, string binding,
            IEnumerable<OriginalSpsSourceSampler> samplers = null, IEnumerable<SignedScalarInputRange> signedScalarInputRanges = null)
        {
            OriginalProgramIndex = original; Stage = stage; OriginalInstanceStage = instance; Buffers = buffers; Arrays = arrays; Textures = textures;
            LinkedOriginalProgramIndices = linked; Bank = bank; BankBindingName = binding;
            Samplers = System.Array.AsReadOnly((samplers ?? System.Array.Empty<OriginalSpsSourceSampler>()).ToArray());
            SignedScalarInputRanges = System.Array.AsReadOnly((signedScalarInputRanges ?? System.Array.Empty<SignedScalarInputRange>()).ToArray());
        }
        /// <summary>Index of the unchanged original MONO program.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Original vertex1 or fragment0.</summary>
        public int Stage { get; }
        /// <summary>Original logical V/base/array proof; null for an original static selector.</summary>
        public OriginalInstanceStagePlan OriginalInstanceStage { get; }
        /// <summary>Complete original flat groups, including every unread word; original source programs and records retain their bindings.</summary>
        public IReadOnlyList<OriginalSpsSourceBuffer> Buffers { get; }
        /// <summary>Complete unchanged original instance arrays and declared native member ownership.</summary>
        public IReadOnlyList<OriginalInstanceSourceArray> Arrays { get; }
        /// <summary>Every unchanged original texture view and sampler association; paired source eyes require bit-identical views.</summary>
        public IReadOnlyList<OriginalSpsSourceTexture> Textures { get; }
        /// <summary>Exact original inline sampler descriptors and occurrence order; all descriptor bits and native bindings remain unfulfilled.</summary>
        public IReadOnlyList<OriginalSpsSourceSampler> Samplers { get; }
        /// <summary>Omits the unused inline-sampler contract from existing JSON reports.</summary>
        public bool ShouldSerializeSamplers() => Samplers.Count != 0;
        /// <summary>Immutable required ranges on unchanged original signed Int32 inputs, identified before bank relocation.</summary>
        /// <remarks>Each original source eye must satisfy every range before drawing. Conversion supplies no validator or producer and does not clamp values.</remarks>
        public IReadOnlyList<SignedScalarInputRange> SignedScalarInputRanges { get; }
        /// <summary>Omits the unused signed-input precondition from existing JSON reports.</summary>
        public bool ShouldSerializeSignedScalarInputRanges() => SignedScalarInputRanges.Count != 0;
        /// <summary>Every proved original stage link, retaining the original selectors.</summary>
        public IReadOnlyList<int> LinkedOriginalProgramIndices { get; }
        /// <summary>Complete original left native group followed by complete original right native group at the reported slot; null when this requirement adds no bank.</summary>
        /// <remarks>Both stages may have banks. A target equal to its source replaces that declaration/binding only in the generated SPI copy;
        /// complete original records/programs remain retained. Several requirements can describe the separate banks for one source stage.</remarks>
        public MonoOriginalBufferBank Bank { get; }
        /// <summary>Exact added raw-word group semantic, or null when no bank is added.</summary>
        public string BankBindingName { get; }
        /// <summary>Always true: every unbanked source group, array and padding word must be bit-identical across paired source eyes.</summary>
        public bool RequiresIdenticalPairedUnbankedBits => true;
        /// <summary>Always true: concrete viewport/layer E routing requires each original source viewport origin, extent and depth transform.</summary>
        public bool RequiresExactOriginalSourceViewports => true;
        /// <summary>True for a vertex stage: generated DXBC writes both viewport E and render-target layer E at every exit.</summary>
        public bool RoutesOriginalSourceViewports => Stage == 1;
        /// <summary>True for a vertex stage: native D3D11 OPTIONS3 VPAndRTArrayIndexFromAnyShaderFeedingRasterizer capability remains mandatory and unfulfilled.</summary>
        public bool RequiresVpAndRtArrayIndexFromVertexShader => Stage == 1;
        /// <summary>Two exact original source viewports are required for vertex routing; fragments add no viewport output.</summary>
        public int RequiredSourceViewportCount => Stage == 1 ? 2 : 0;
        /// <summary>Always false; native draw, data, source-eye association and capability admission remain unfulfilled.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }
}
