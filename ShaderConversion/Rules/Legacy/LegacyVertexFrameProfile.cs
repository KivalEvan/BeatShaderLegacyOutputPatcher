using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Only the exact Vertex family admitted by LegacyVertexLightingProfile uses this layout.
    // The generated MAD consumes native ambient RGB directly; the public CG macro's *2
    // is not a producer transform for that instruction. No native ambient value is inferred.
    internal sealed class LegacyVertexFrameProfile
    {
        internal RuntimeBufferPlan Buffer { get; }
        internal IReadOnlyList<int> ReadableMasks { get; }
        private readonly bool stereo;
        private readonly string sourceVersion;

        private LegacyVertexFrameProfile(bool stereo, List<RuntimeBufferParameter> fields, int[] masks, string sourceVersion)
        {
            this.stereo = stereo;
            this.sourceVersion = sourceVersion;
            Buffer = new RuntimeBufferPlan("UnityPerFrame", "_ShaderConversion_LegacyVertexFrame" + (sourceVersion == "2019.4.28f1" ? "2019" : sourceVersion == "2018.1.6f1" ? "2018_1" : "")
                + (stereo ? "Spi_96" : "Mono_368"),
                stereo ? 96 : 368, fields.AsReadOnly(), RuntimeBufferLifetime.Draw);
            ReadableMasks = System.Array.AsReadOnly(masks);
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("LegacyVertexFrameProducer", Buffer.BindingName,
                "UNFULFILLED original Unity " + sourceVersion + " Vertex frame producer: before each actual renderer/camera/pass/draw, supply the exact original Float32 glstate_lightmodel_ambient bits at byte 0. "
                + "The original generated MAD uses RGB as the material ambient multiplier and adds authored emission. Its encoding, intensity transform and physical units are not established beyond those original consumed bits. "
                + "Do not substitute RenderSettings.ambientLight, ambientProbe, SH coefficients, URP ambient, fixture constants, zero, or an inferred factor-of-two/gamma/linear/intensity transform. Preserve the stored fourth component without assigning it a meaning; it remains unread. "
                + (stereo
                    ? "The 96-byte source frame contains no matrices or eye index. Preserve its shared original SPS ambient value. The separate UnityStereoGlobals matrices and UnityStereoEyeIndex use the existing SPI relocation and eye replacement, not a scalar eye or invented world camera. "
                    : "Supply the exact original MONO view, inverse-view and view-projection matrix bits at bytes 144, 208 and 272 for this draw, in the reported four-row layout. Preserve the source projection convention and target orientation. No eye-index field is present. ")
                + "Keep this frame consistent with the original selected-light arrays and count for the same draw. Preserve original ambient/emission/specular arithmetic and authored material overrides. Refresh for camera, scene and draw changes; no provider or scheduling service is supplied. "
                + "Bind only the reported draw-lifetime alias, not host UnityPerFrame. Unreported gaps must remain unread. Reject runtime registration until every original-value and delivery obligation is fulfilled.", subshader, pass);

        internal static LegacyVertexFrameProfile Create(AssetTypeValueField buffer, bool stereo, Func<long, string> name, string sourceVersion = "2018.3.10f1")
            => CreateCore(buffer, stereo, name, sourceVersion, false);

        internal static LegacyVertexFrameProfile CreateWithSource(AssetTypeValueField buffer, bool stereo,
            Func<long, string> name, string sourceVersion, AssetTypeValueField record, int stage,
            ShaderSerializationSchema schema, int envelopeVersion)
        {
            Require(stage == 1, "Original Vertex frame requires its vertex stage");
            return CreateCore(buffer, stereo, name, sourceVersion,
                LegacyVertexSourceShape.IsGlobalSource(schema, envelopeVersion, record, stage));
        }

        private static LegacyVertexFrameProfile CreateCore(AssetTypeValueField buffer, bool stereo,
            Func<long, string> name, string sourceVersion, bool globalSourceShape)
        {
            Require(LegacyVertexSourceShape.IsEstablishedVersion(sourceVersion) || globalSourceShape,
                "Unqualified Vertex frame source version or serialization shape");
            var size = Number(buffer, "m_Size");
            RequireValid(size > 0 && size % 16 == 0, "Invalid vertex-frame byte size");
            RequireLimit(size <= 65536, "Vertex-frame buffer exceeds the constant-buffer byte limit");
            Require(Items(buffer, "m_StructParams").Count == 0, "Unsupported vertex-frame structured field");
            var vectors = Items(buffer, "m_VectorParams"); var matrices = Items(buffer, "m_MatrixParams");
            var all = vectors.Concat(matrices).ToArray();
            RequireValid(all.Select(p => name(Number(p, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == all.Length,
                "Duplicate vertex-frame field");
            var occupied = new bool[(int)size / 4];
            foreach (var p in all)
            {
                var matrix = matrices.Contains(p); var width = Number(p, matrix ? "m_RowCount" : "m_Dim");
                var offset = Number(p, "m_Index"); var count = Number(p, "m_ArraySize");
                RequireValid(offset >= 0 && offset % 4 == 0 && count >= 0, "Invalid vertex-frame field range");
                RequireLimit(count <= 4096, "Vertex-frame array exceeds the supported size");
                Require((Number(p, "m_Type") == 0 || Number(p, "m_Type") == 1) && width >= 1 && width <= 4,
                    "Unsupported vertex-frame numeric shape");
                var bytes = Math.Max(1, count) * (matrix ? 16 * width : count > 0 ? 16 : 4 * width);
                RequireValid(offset + bytes <= size, "Vertex-frame field exceeds its buffer");
                for (long lane = offset / 4; lane < (offset + bytes) / 4; lane++)
                {
                    RequireValid(!occupied[(int)lane], "Overlapping vertex-frame fields");
                    occupied[(int)lane] = true;
                }
            }
            Require(size == (stereo ? 96 : 368) && vectors.Count == 1 && matrices.Count == (stereo ? 0 : 3),
                "Unqualified original Vertex frame layout or stereo mode");
            var fields = new List<RuntimeBufferParameter> { new RuntimeBufferParameter("glstate_lightmodel_ambient", 0, 4) };
            if (!stereo)
            {
                fields.Add(new RuntimeBufferParameter("unity_MatrixV", 144, 4, matrixRows: 4));
                fields.Add(new RuntimeBufferParameter("unity_MatrixInvV", 208, 4, matrixRows: 4));
                fields.Add(new RuntimeBufferParameter("unity_MatrixVP", 272, 4, matrixRows: 4));
            }
            var masks = new int[(int)size / 16];
            foreach (var field in fields)
            {
                var p = all.SingleOrDefault(v => name(Number(v, "m_NameIndex")) == field.Semantic);
                Require(p != null && Number(p, "m_Index") == field.ByteOffset && Number(p, "m_Type") == 0 && Number(p, "m_ArraySize") == 0
                    && (field.MatrixRows == 0 ? vectors.Contains(p) && Number(p, "m_Dim") == 4 : matrices.Contains(p) && Number(p, "m_RowCount") == 4),
                    "Unqualified original Vertex frame field: " + field.Semantic);
                for (int row = 0; row < Math.Max(1, field.MatrixRows); row++) masks[field.ByteOffset / 16 + row] = field.MatrixRows == 0 ? 7 : 15;
            }
            return new LegacyVertexFrameProfile(stereo, fields, masks, sourceVersion);
        }
    }
}
