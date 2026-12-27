using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11Original2021Source
    {
        // Separate from Preserve and its caches. A complete source/view cohort is
        // rederived before the exact generated MOVC read occurrences can qualify.
        internal static StageConversionResult RepairTwoElementCameraArray(byte[] original, Original2021StagePlan plan,
            OriginalStaticFirstEyeField field, IReadOnlyList<byte[]> vertices,
            IReadOnlyList<Original2021StagePlan> vertexPlans, out D3D11OriginalTwoElementArrayBoundsRepair.Witness witness)
        {
            if (original == null || plan == null || field == null || vertices == null || vertexPlans == null)
                throw new ArgumentNullException();
            witness = null;
            try
            {
                var source = PreserveWithOriginalStereoBufferViews(original, plan, vertices, vertexPlans);
                if (!source.Success) return source;
                Require(source.Report.OriginalBufferViewReads.Count == 1,
                    "Camera array repair requires exactly one original opaque view read");
                var generated = D3D11OriginalTwoElementArrayBoundsRepair.Prepare(original, plan, field,
                    source.Report.OriginalBufferViewReads[0], out var prepared);
                var pixel = ReadWithArrayBounds(generated, plan, boundedCamera: prepared);
                Require(pixel.ViewReads == null || pixel.ViewReads.Count == 0,
                    "Camera array repair leaves another original view obligation");
                for (int index = 0; index < vertices.Count; index++)
                    RequireLink(Read((byte[])vertices[index].Clone(), vertexPlans[index]), vertexPlans[index], pixel, plan);
                var result = Preserved(generated, plan, pixel);
                result.Report.OriginalInstructionCount = source.Report.OriginalInstructionCount;
                result.Report.UnchangedOriginalInstructionCount = source.Report.OriginalInstructionCount - 2;
                result.Report.InsertedInstructionCount = 4;
                result.Report.ChangedOriginalInstructionOffsets = Array.AsReadOnly(new[] {
                    prepared.TemporaryDeclarationOffset, prepared.ReadOffset }.OrderBy(value => value).ToArray());
                witness = prepared;
                return result;
            }
            catch (UnsupportedProgramException error)
            { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }
    }
}
