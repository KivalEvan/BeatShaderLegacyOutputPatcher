using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;

namespace ShaderConversion
{
    /// <summary>Original instance buffer bits and their private alias, separate from ordinary zero-padding buffer plans.</summary>
    public sealed class OriginalInstanceBufferRequirement
    {
        internal OriginalInstanceBufferRequirement(OriginalInstanceArrayBinding layout, string mode, string family = "2019")
        {
            Layout = layout;
            bool material = layout.Profile == OriginalInstanceArrayProfile.MaterialColorControls || layout.Profile == OriginalInstanceArrayProfile.MaterialGlow;
            bool sprite = layout.Profile == OriginalInstanceArrayProfile.SpriteRenderer;
            ProducerKind = material ? "MaterialProperties" : sprite ? "NativeSpriteRenderer" : layout.ElementStrideBytes == 128 ? "ObjectMatrices" : layout.ElementStrideBytes == 112 ? "ShAndBakedOcclusion" : "LightmapTransform";
            SourceName = material ? "UnityInstancing_Props" : sprite ? "UnityInstancing_PerDrawSprite" : layout.ElementStrideBytes == 128 ? "UnityInstancing_PerDraw0" : "UnityInstancing_PerDraw2";
            MaterialProperties = Array.AsReadOnly(layout.Profile == OriginalInstanceArrayProfile.MaterialColorControls
                ? new[] { new RuntimeBufferParameter("_Speed", 0, 1), new RuntimeBufferParameter("_Size", 4, 1), new RuntimeBufferParameter("_Rotate", 8, 1),
                    new RuntimeBufferParameter("_Color", 16, 4), new RuntimeBufferParameter("_FresnelStrength", 32, 1), new RuntimeBufferParameter("_Rainbow", 36, 1),
                    new RuntimeBufferParameter("_Glow", 40, 1), new RuntimeBufferParameter("_Fresnel", 44, 1) }
                : layout.Profile == OriginalInstanceArrayProfile.MaterialGlow ? new[] { new RuntimeBufferParameter("_Glow", 0, 1) } : new RuntimeBufferParameter[0]);
            BindingName = "_ShaderConversion_OriginalInstance" + family + "_" + mode + "_" + ProducerKind + "_" + layout.ByteSize;
        }
        /// <summary>Exact interleaved layout, declared prefix and consumed lanes.</summary>
        public OriginalInstanceArrayBinding Layout { get; }
        /// <summary>Original group semantic. No host group with the same name proves equivalence.</summary>
        public string SourceName { get; }
        /// <summary>Private alias for all original bytes at draw lifetime.</summary>
        public string BindingName { get; }
        /// <summary>Distinct original producer: object matrices, SH with baked occlusion, lightmap atlas transforms, native SpriteRenderer data, or authored material properties.</summary>
        public string ProducerKind { get; }
        /// <summary>Authored material fields within one original element, at byte offsets relative to that element; empty for engine arrays.</summary>
        /// <remarks>Preserve each logical instance's original resolved values, including material overrides, unread lanes and padding. These fields supply no producer or defaults.</remarks>
        public IReadOnlyList<RuntimeBufferParameter> MaterialProperties { get; }
        /// <summary>True for the original SH array, whose C.w contains per-instance baked occlusion rather than ambient padding.</summary>
        public bool ShCWIsOriginalBakedOcclusion => Layout.ElementStrideBytes == 112;
        /// <summary>Always true, including unread fields and padding. This descriptor never authorizes zero filling.</summary>
        public bool PreserveAllOriginalBits => true;
    }

    /// <summary>Unfulfilled native draw, buffer and stage-delivery obligations for an offline-qualified original instance stage.</summary>
    public sealed class OriginalInstanceStageRequirement
    {
        internal OriginalInstanceStageRequirement(OriginalInstanceStagePlan plan, int originalProgramIndex, IEnumerable<int> linkedPrograms)
            : this(plan, originalProgramIndex, linkedPrograms, "2019.4.28f1") { }

        internal OriginalInstanceStageRequirement(OriginalInstanceStagePlan plan, int originalProgramIndex, IEnumerable<int> linkedPrograms, string sourceVersion)
        {
            if (sourceVersion != "2019.4.28f1" && sourceVersion != "2018.1.6f1" && sourceVersion != "2019.3.15f1" && sourceVersion != "2019.3.2f1") throw new ArgumentOutOfRangeException(nameof(sourceVersion));
            SourceVersion = sourceVersion;
            var family = sourceVersion == "2018.1.6f1" ? "2018_1" : sourceVersion == "2019.4.28f1" ? "2019" : sourceVersion == "2019.3.15f1" ? "2019_3_15" : "2019_3_2";
            Plan = plan;
            OriginalProgramIndex = originalProgramIndex;
            var mode = plan.Mode == OriginalObjectInstanceMode.PairedStereo ? "Spi" : "Mono";
            BaseBindingName = plan.BaseBufferRegister.HasValue ? "_ShaderConversion_OriginalInstance" + family + "_" + mode + "_DrawInfo_16" : null;
            Buffers = Array.AsReadOnly(plan.Arrays.Select(a => new OriginalInstanceBufferRequirement(a, mode, family)).ToArray());
            LinkedOriginalPrograms = linkedPrograms == null ? null : Array.AsReadOnly(linkedPrograms.ToArray());
        }
        /// <summary>Exact original author version.</summary>
        public string SourceVersion { get; }
        /// <summary>Conditional draw domain and fixed array profiles. These are not native capacity or dispatch certificates.</summary>
        public OriginalInstanceStagePlan Plan { get; }
        /// <summary>Original owner program-table index for this exact stage contract, not an appended or native program address.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Private alias for the original 16-byte base group, or null for an unread fragment carrier or a vertex proved to have no original base/instance input.</summary>
        public string BaseBindingName { get; }
        /// <summary>Original array bytes and separate producer identities. Every buffer remains interleaved and draw-owned.</summary>
        public IReadOnlyList<OriginalInstanceBufferRequirement> Buffers { get; }
        /// <summary>Every compatible opposite-stage original program table index in this pass, or null for a stage-only probe without a whole-owner proof.</summary>
        /// <remarks>Indices are source evidence, not native addresses. Whole-owner conversion requires nonempty, independently proved links for every instanced record.</remarks>
        public IReadOnlyList<int> LinkedOriginalPrograms { get; }
        /// <summary>Always false. No original producer, native stage dispatch, resource ownership or eye correspondence is supplied.</summary>
        public bool RuntimeVerified => false;
    }
}
