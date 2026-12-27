using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;

namespace ShaderConversion
{
    /// <summary>Exact original player MONO occurrence and its complete per-eye raw native-bank derivative.</summary>
    /// <remarks>All original source words, resources, viewports and native dispatch remain unfulfilled obligations.
    /// This immutable descriptor supplies no provider, selector activation or runtime admission.</remarks>
    public sealed class Unity2021MonoSourceData
    {
        internal Unity2021MonoSourceData(string version, int originalProgram, int originalParameter, int bucket, int addedProgram, int addedParameter,
            Unity2021MonoSourcePlan plan, IEnumerable<Original2021SourceBuffer> buffers, IEnumerable<OriginalSpsSourceTexture> textures,
            IEnumerable<Unity2021MonoSourceBank> banks, IEnumerable<int> sourceLinks, IEnumerable<int> selectedLinks)
        {
            SourceUnityVersion = version; OriginalProgramIndex = originalProgram; OriginalParameterIndex = originalParameter; OriginalPlayerBucket = bucket;
            AppendedProgramIndex = addedProgram; AppendedParameterIndex = addedParameter;
            Plan = plan ?? throw new ArgumentNullException(nameof(plan));
            Buffers = Array.AsReadOnly(buffers.ToArray()); Textures = Array.AsReadOnly(textures.ToArray()); Banks = Array.AsReadOnly(banks.ToArray());
            LinkedOriginalProgramIndices = Array.AsReadOnly(sourceLinks.ToArray()); SelectedOriginalProgramIndices = Array.AsReadOnly(selectedLinks.ToArray());
        }
        /// <summary>Original serialized member Unity version used by the source-bound conversion.</summary>
        public string SourceUnityVersion { get; }
        /// <summary>Unchanged original MONO program-table index.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Unchanged original variant-parameter entry index.</summary>
        public int OriginalParameterIndex { get; }
        /// <summary>Original collapsed player bucket.</summary>
        public int OriginalPlayerBucket { get; }
        /// <summary>Added SPI program entry index.</summary>
        public int AppendedProgramIndex { get; }
        /// <summary>Added parameter entry preserving original groups and declaring fresh raw banks.</summary>
        public int AppendedParameterIndex { get; }
        /// <summary>Complete immutable original metadata and fresh source-eye bank addresses.</summary>
        public Unity2021MonoSourcePlan Plan { get; }
        /// <summary>Complete original common and variant field ownership, including original group extents and padding obligations.</summary>
        public IReadOnlyList<Original2021SourceBuffer> Buffers { get; }
        /// <summary>Original texture and sampler associations; both source eyes require identical resources and contents.</summary>
        public IReadOnlyList<OriginalSpsSourceTexture> Textures { get; }
        /// <summary>Fresh native group aliases paired with exact whole-source mappings.</summary>
        public IReadOnlyList<Unity2021MonoSourceBank> Banks { get; }
        /// <summary>Every proved compatible original MONO opposite-stage occurrence.</summary>
        public IReadOnlyList<int> LinkedOriginalProgramIndices { get; }
        /// <summary>Every compatible selected opposite-stage source occurrence for the generated SPI cohort.</summary>
        public IReadOnlyList<int> SelectedOriginalProgramIndices { get; }
        /// <summary>Always true; every original left/right word, including unread bytes and padding, must be retained.</summary>
        public bool RequiresAllOriginalBufferBits => true;
        /// <summary>Always true; original source viewport origins, extents, scissors and depth transforms must be delivered.</summary>
        public bool RequiresExactOriginalSourceViewports => true;
        /// <summary>Two source viewports for a vertex stage; a fragment adds no viewport output.</summary>
        public int RequiredSourceViewportCount => Plan.Source.Stage == 1 ? 2 : 0;
        /// <summary>True for a vertex derivative; native OPTIONS3 capability remains required.</summary>
        public bool RequiresVpAndRtArrayIndexFromVertexShader => Plan.Source.Stage == 1;
        /// <summary>Always false; metadata and compiled proofs do not authorize native execution.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }

    /// <summary>One fresh native alias containing complete original left-draw words followed by complete right-draw words.</summary>
    public sealed class Unity2021MonoSourceBank
    {
        internal Unity2021MonoSourceBank(string binding, MonoOriginalBufferBank mapping)
        { BindingName = binding; Mapping = mapping; }
        /// <summary>Exact added native group name; this is not an implemented provider.</summary>
        public string BindingName { get; }
        /// <summary>Immutable original and target slots and complete per-eye word extent.</summary>
        public MonoOriginalBufferBank Mapping { get; }
    }
}
