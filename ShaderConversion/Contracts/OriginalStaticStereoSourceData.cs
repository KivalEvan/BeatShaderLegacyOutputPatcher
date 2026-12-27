using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;

namespace ShaderConversion
{
    /// <summary>Exact static source correspondence and unfulfilled native inputs for an appended compatibility stage.</summary>
    public sealed class OriginalStaticStereoSourceData
    {
        internal OriginalStaticStereoSourceData(int original, int converted, int stage, bool stereo, IEnumerable<int> paired,
            IEnumerable<int> linked, IEnumerable<OriginalSpsSourceBuffer> buffers, IEnumerable<OriginalSpsSourceTexture> textures,
            IEnumerable<MonoOriginalBufferBank> banks, IEnumerable<string> names, IEnumerable<OriginalSpsSourceSampler> samplers = null)
        {
            OriginalProgramIndex = original; ConvertedProgramIndex = converted; Stage = stage; SourceHasStereoSelector = stereo;
            PairedOriginalProgramIndices = Array.AsReadOnly(paired.ToArray()); LinkedOriginalProgramIndices = Array.AsReadOnly(linked.ToArray());
            Buffers = Array.AsReadOnly(buffers.ToArray()); Textures = Array.AsReadOnly(textures.ToArray());
            Banks = Array.AsReadOnly(banks.ToArray()); BankBindingNames = Array.AsReadOnly(names.ToArray());
            Samplers = Array.AsReadOnly((samplers ?? Array.Empty<OriginalSpsSourceSampler>()).ToArray());
        }
        /// <summary>Retained original static source program, with its original selector and layout.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Appended compatibility program using the same original selector plus its compatibility marker.</summary>
        public int ConvertedProgramIndex { get; }
        /// <summary>Original vertex1 or pixel0.</summary>
        public int Stage { get; }
        /// <summary>True when the source carries the stored SPI selector but has no compiled eye or instance mechanics.</summary>
        public bool SourceHasStereoSelector { get; }
        /// <summary>Every corresponding opposite-mode source proved identical after complete native field address mapping.</summary>
        public IReadOnlyList<int> PairedOriginalProgramIndices { get; }
        /// <summary>Every opposite-stage source reachable through the projected selectors and proved linked.</summary>
        public IReadOnlyList<int> LinkedOriginalProgramIndices { get; }
        /// <summary>Complete original native groups; all words, padding and overrides remain required independently for each source eye.</summary>
        public IReadOnlyList<OriginalSpsSourceBuffer> Buffers { get; }
        /// <summary>Unchanged original texture views and sampler associations, required bit-identical across paired source eyes.</summary>
        public IReadOnlyList<OriginalSpsSourceTexture> Textures { get; }
        /// <summary>Exact original inline sampler descriptors and occurrence order, required bit-identical across paired source eyes.</summary>
        public IReadOnlyList<OriginalSpsSourceSampler> Samplers { get; }
        /// <summary>Omits the unused inline-sampler contract from existing JSON reports.</summary>
        public bool ShouldSerializeSamplers() => Samplers.Count != 0;
        /// <summary>Complete left group followed by complete right group for each stereo derivative; empty for unchanged MONO copies.</summary>
        public IReadOnlyList<MonoOriginalBufferBank> Banks { get; }
        /// <summary>Added private raw bank bindings in the same order as Banks.</summary>
        public IReadOnlyList<string> BankBindingNames { get; }
        /// <summary>True for a stereo vertex derivative: original viewport E and render-target layer E are emitted at every exit.</summary>
        public bool RoutesOriginalSourceViewports => SourceHasStereoSelector && Stage == 1;
        /// <summary>True for a stereo vertex derivative: native OPTIONS3 viewport/layer output support remains mandatory.</summary>
        public bool RequiresVpAndRtArrayIndexFromVertexShader => RoutesOriginalSourceViewports;
        /// <summary>Always false. Native data, source-eye association, state, scheduling and paired dispatch remain unfulfilled.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }
}
