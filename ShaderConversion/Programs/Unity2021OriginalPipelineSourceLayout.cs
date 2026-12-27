using System.Collections.Generic;
using AssetsTools.NET;
using ShaderConversion.Core;

namespace ShaderConversion
{
    // Only native metadata composition is shared with the two-stage reader. The actual stage
    // and every compiled address are qualified by the separate complete-pipeline proof.
    internal sealed class Unity2021OriginalPipelineSourceLayout
    {
        internal OriginalSpiPipelineStagePlan Plan;
        internal IReadOnlyList<Original2021SourceBuffer> Buffers;
        internal IReadOnlyList<OriginalSpsSourceTexture> Textures;

        internal static Unity2021OriginalPipelineSourceLayout Read(Unity2021Parameters parameters,
            AssetTypeValueField common, IReadOnlyDictionary<long, string> names, int stage, bool stereo, byte[] source,
            bool allowMaterialArrays = false)
        {
            var original = Unity2021OriginalSourceLayout.ReadWithSource(parameters, common, names, stage == 0 ? 0 : 1, stereo, source,
                allowMaterialArrays);
            var plan = original.Plan;
            return new Unity2021OriginalPipelineSourceLayout {
                Plan = new OriginalSpiPipelineStagePlan(stage, stereo, plan.Buffers, plan.Textures, plan.Samplers,
                    plan.StereoBuffer, plan.StereoBanks, plan.BaseBuffer),
                Buffers = original.Buffers, Textures = original.Textures };
        }
    }
}
