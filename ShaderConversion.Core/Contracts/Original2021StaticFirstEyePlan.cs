using System;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Exact paired native MONO/stereo metadata for a static first-eye source.</summary>
    /// <remarks>The vertex constructor requires canonical UnityPerDraw176, MONO UnityPerFrame368 and stereo UnityStereoGlobals1088.
    /// The pixel constructor retains independently qualified complete field associations. Both retain immutable source plans and supply no native values, resources or dispatch.</remarks>
    public sealed class Original2021StaticFirstEyePlan
    {
        /// <summary>Retains immutable source plans after checking their complete canonical object/VP layouts.</summary>
        /// <param name="mono">Original SM4 MONO vertex metadata; its sole frame field is VP at byte272.</param>
        /// <param name="stereo">Original SM4 stereo vertex metadata; its sole paired field is VP[2] at byte384.</param>
        /// <exception cref="ArgumentNullException">A plan is null.</exception>
        /// <exception cref="ArgumentException">The plans contain other slots, banks, arrays or resources.</exception>
        public Original2021StaticFirstEyePlan(Original2021StagePlan mono, Original2021StagePlan stereo)
        {
            Mono = mono ?? throw new ArgumentNullException(nameof(mono));
            Stereo = stereo ?? throw new ArgumentNullException(nameof(stereo));
            bool Common(Original2021StagePlan plan) => plan.Stage == 1 && !plan.BaseBuffer.HasValue
                && plan.Textures.Count == 0 && plan.Samplers.Count == 0 && plan.Buffers.Count == 2
                && plan.Buffers.Select(b => b.Register).OrderBy(r => r).SequenceEqual(new[] { 0, 1 })
                && plan.Buffers.All(b => b.ElementStrideRows == 0);
            bool Draw(Original2021StagePlan plan)
            {
                var draw = plan.Buffers.Single(b => b.Register == 0);
                return draw.Rows == 11 && draw.ReadableMasks.Take(4).All(m => m == 15)
                    && (draw.ReadableMasks.Skip(4).Take(4).All(m => m == 0) || draw.ReadableMasks.Skip(4).Take(4).All(m => m == 15))
                    && draw.ReadableMasks.Skip(8).All(m => m == 0);
            }
            bool Camera(Original2021StagePlan plan, int rows, int first, int count)
            {
                var camera = plan.Buffers.Single(b => b.Register == 1);
                return camera.Rows == rows && camera.ReadableMasks.SequenceEqual(Enumerable.Range(0, rows)
                    .Select(row => row >= first && row < first + count ? 15 : 0));
            }
            if (!Common(mono) || !Common(stereo) || !Draw(mono) || !Draw(stereo)
                || !mono.Buffers.Single(b => b.Register == 0).ReadableMasks.SequenceEqual(stereo.Buffers.Single(b => b.Register == 0).ReadableMasks)
                || mono.Stereo || mono.StereoBuffer.HasValue || mono.StereoBanks.Count != 0
                || !stereo.Stereo || stereo.StereoBuffer != 1 || stereo.StereoBanks.Count != 1
                || stereo.StereoBanks[0].SourceRow != 24 || stereo.StereoBanks[0].TargetRow != 24 || stereo.StereoBanks[0].RowCount != 8
                || !Camera(mono, 23, 17, 4) || !Camera(stereo, 68, 24, 8))
                throw new ArgumentException("Static first-eye source requires exact canonical paired object/VP layouts");
        }
        /// <summary>Retains a complete immutable field-address proof for paired MONO/static-first-eye pixel sources.</summary>
        /// <param name="pairedFields">Non-null complete stage-0 metadata and native field associations, independently qualified by the caller.</param>
        /// <exception cref="ArgumentNullException">The field plan is null.</exception>
        /// <exception cref="ArgumentException">The field plan describes a vertex stage.</exception>
        /// <remarks>Source plans and fields are immutable and retained without copying. This supplies no source values, resources or draw admission.</remarks>
        public Original2021StaticFirstEyePlan(OriginalStaticFirstEyePlan pairedFields)
        {
            PairedFields = pairedFields ?? throw new ArgumentNullException(nameof(pairedFields));
            if (pairedFields.Mono.Stage != 0) throw new ArgumentException("Static first-eye field plan requires a pixel stage", nameof(pairedFields));
            Mono = pairedFields.Mono; Stereo = pairedFields.Stereo;
        }
        /// <summary>Unchanged MONO source metadata.</summary>
        public Original2021StagePlan Mono { get; }
        /// <summary>Unchanged native stereo source metadata.</summary>
        public Original2021StagePlan Stereo { get; }
        /// <summary>Complete immutable pixel field associations, or null for the canonical vertex VP constructor.</summary>
        /// <remarks>Json.NET omits a null value through the accompanying ShouldSerialize method; other serializers may expose the additive null property.</remarks>
        public OriginalStaticFirstEyePlan PairedFields { get; }
        /// <summary>Omits the absent pixel mapping from Json.NET reports for existing canonical vertex plans.</summary>
        public bool ShouldSerializePairedFields() => PairedFields != null;
    }
}
