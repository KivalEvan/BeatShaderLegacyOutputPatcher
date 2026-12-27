using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;

namespace ShaderConversion
{
    /// <summary>Exact retained Unity 2019.4.28 builtin-stereo lineage and unfulfilled native ABI for a private compatibility stage.</summary>
    public sealed class OriginalBuiltinMultiviewSourceData
    {
        internal OriginalBuiltinMultiviewSourceData(int original, int converted, string mode, long requirements,
            string recordHash, string envelopeHash, string programHash, IEnumerable<string> global, IEnumerable<string> local,
            IEnumerable<int> linked, OriginalSpiSourceLayout layout, int? view, int? eyes)
        {
            OriginalProgramIndex = original; ConvertedProgramIndex = converted; OriginalMode = mode;
            OriginalShaderRequirements = requirements; OriginalRecordSha256 = recordHash; OriginalEnvelopeSha256 = envelopeHash;
            GeneratedProgramSha256 = programHash; GlobalSelectors = Array.AsReadOnly(global.ToArray()); LocalSelectors = Array.AsReadOnly(local.ToArray());
            LinkedOriginalProgramIndices = Array.AsReadOnly(linked.OrderBy(i => i).ToArray()); TargetPlan = layout.Plan;
            Buffers = layout.Buffers; Textures = layout.Textures; Samplers = layout.Samplers;
            OriginalInstanceStage = layout.InstanceStage; InstanceArrays = layout.InstanceArrays ?? Array.Empty<OriginalInstanceSourceArray>();
            OriginalViewRegister = view; OriginalEyeIndicesRegister = eyes;
        }
        /// <summary>Index of the unchanged original program.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Index of its appended compatibility program.</summary>
        public int ConvertedProgramIndex { get; }
        /// <summary>Measured source protocol: SPI or OVR. No original selector is relabeled.</summary>
        public string OriginalMode { get; }
        /// <summary>Version of the authenticated original builtin compiler protocol.</summary>
        public string SourceUnityVersion => "2019.4.28f1";
        /// <summary>Original hardware view-ordinal count established by UNITY_DECLARE_MULTIVIEW(2), never by supplied eye-index values.</summary>
        public int BuiltinViewCount => 2;
        /// <summary>Unchanged original serialized Unity requirement mask, distinct from DXBC SFI0.</summary>
        public long OriginalShaderRequirements { get; }
        /// <summary>SHA-256 of the complete original stage metadata record.</summary>
        public string OriginalRecordSha256 { get; }
        /// <summary>SHA-256 of the complete unchanged original envelope.</summary>
        public string OriginalEnvelopeSha256 { get; }
        /// <summary>SHA-256 of the exact generated stage DXBC.</summary>
        public string GeneratedProgramSha256 { get; }
        /// <summary>Complete original global selector vector in native order.</summary>
        public IReadOnlyList<string> GlobalSelectors { get; }
        /// <summary>Complete original local selector vector in native order.</summary>
        public IReadOnlyList<string> LocalSelectors { get; }
        /// <summary>Every compatible opposite-stage source in this complete selector/model/tier cohort.</summary>
        public IReadOnlyList<int> LinkedOriginalProgramIndices { get; }
        /// <summary>Validation ABI of the generated SPI program, retaining original buffer/resource addresses.</summary>
        /// <remarks>The target SPI role does not assert that the original source used SPI. OriginalMode records that distinction.</remarks>
        public Original2021StagePlan TargetPlan { get; }
        /// <summary>Complete original native groups, including unread words and padding; no host aliases or values are supplied.</summary>
        public IReadOnlyList<OriginalSpsSourceBuffer> Buffers { get; }
        /// <summary>Unchanged original texture views and sampler associations.</summary>
        public IReadOnlyList<OriginalSpsSourceTexture> Textures { get; }
        /// <summary>Unchanged original inline sampler descriptors and order.</summary>
        public IReadOnlyList<OriginalSpsSourceSampler> Samplers { get; }
        /// <summary>Original logical instance/base contract, if present; its native source bounds remain unfulfilled.</summary>
        public OriginalInstanceStagePlan OriginalInstanceStage { get; }
        /// <summary>Unchanged native instance array layouts and original capacity.</summary>
        public IReadOnlyList<OriginalInstanceSourceArray> InstanceArrays { get; }
        /// <summary>Original OVR builtin register, or null for other stages.</summary>
        public int? OriginalViewRegister { get; }
        /// <summary>Original Float4[2] eye-indices register, or null for other stages. Its bits are never assumed to be identity values.</summary>
        public int? OriginalEyeIndicesRegister { get; }
        /// <summary>Always true: native original field bits, visible views, producers, view order and lifetimes are required.</summary>
        public bool RequiresExactOriginalNativeData => true;
        /// <summary>Always true: target P=2V+E dispatch and original view0/1-to-E association are unfulfilled.</summary>
        public bool RequiresOriginalPairedDispatch => true;
        /// <summary>Always false. Conversion provides no renderer, native producer or runtime admission.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }
}
