using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class OriginalSpiTwoElementArrayBoundsProfile
    {
        internal static StageConversionResult Convert(byte[] original, OriginalSpiSourceLayout mono,
            OriginalSpiSourceLayout stereo, IReadOnlyList<byte[]> vertices, IReadOnlyList<Original2021StagePlan> plans,
            out D3D11OriginalTwoElementArrayBoundsRepair.Witness witness)
        {
            var fields = OriginalSpiCameraPositionProfile.Read(mono.WithOriginalViews(false), stereo.WithOriginalViews(false));
            var camera = fields.Fields.SingleOrDefault(field => field.StereoRow == 64 && field.Rows == 1
                && field.EyeStrideRows == 1 && field.Mask == 7);
            Require(camera != null, "Camera bounds repair lacks an authenticated original Float3[2] camera field");
            return D3D11Original2021Source.RepairTwoElementCameraArray(original, stereo.WithOriginalViews(false).Plan, camera, vertices, plans, out witness);
        }
    }
}
