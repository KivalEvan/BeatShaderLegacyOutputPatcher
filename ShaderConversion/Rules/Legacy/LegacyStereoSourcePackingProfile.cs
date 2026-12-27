using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Native words stay independent: CameraToWorld is never reconstructed from InvV.
    internal sealed class LegacyStereoSourcePackingProfile
    {
        private static readonly Dictionary<string, int> MatrixOffsets = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["unity_StereoMatrixP"] = 0, ["unity_StereoMatrixV"] = 128, ["unity_StereoMatrixInvV"] = 256,
            ["unity_StereoMatrixVP"] = 384, ["unity_StereoCameraProjection"] = 512,
            ["unity_StereoCameraInvProjection"] = 640, ["unity_StereoCameraToWorld"] = 896
        };
        internal RuntimeBufferPlan Buffer { get; private set; }
        internal RuntimeNativeBufferPlan Source { get; private set; }
        internal IReadOnlyList<int> ReadableMasks { get; private set; }
        internal IReadOnlyList<StereoRowMapping> Rows { get; private set; }
        internal BufferBindingEdit Edit { get; private set; }
        private OriginalStereoSourceCopyData copy;

        internal ShaderRuntimeRequirement Requirement(string version, int subshader, int pass)
            => new ShaderRuntimeRequirement("OriginalStereoSourceCopy", Buffer.BindingName,
                "UNFULFILLED exact original Unity " + version + " paired stereo source words for program"
                + copy.OriginalProgramIndex + ", stage" + copy.Stage + ", cb" + copy.SourceRegister
                + ". Retain the COMPLETE original1088-byte UnityStereoGlobals group for this original camera/renderer/pass/draw, including every original word, unreported field and padding. "
                + "Independently copy only the typed source fields to the reported private1056-byte draw alias using the exact row mappings; preserve Float32 bits, matrix storage, both array elements, camera xyz and original scale/offset values. "
                + "Keep the full original source group separately; packing declared fields is not permission to discard, overwrite or zero source words. Unlisted destination bytes must remain unread. "
                + "Preserve the original selected source-eye, matrix/projection/coordinate conventions, packed-input scale arithmetic, native/material/renderer override precedence, source resources and original draw timing. "
                + "CameraToWorld and InvV are distinct source inputs. Never derive one from the other, invert/transpose a host matrix, reconstruct a camera, inject identity scale/offset or defaults, or bind this alias as host UnityStereoViewBuffer. "
                + "No original producer, snapshot/copy service, resource or draw/eye delivery is supplied. Runtime registration remains rejected until every independent original-input and scheduling obligation is fulfilled.",
                subshader, pass, nativeBuffer: Source) { StereoSourceCopy = copy };

        internal static LegacyStereoSourcePackingProfile CreateIfPresent(AssetTypeValueField group, AssetTypeValueField record,
            int stage, bool stereo, bool namedCapture, int slot, ShaderSerializationSchema schema, int envelopeVersion,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            var matrices = Items(group, "m_MatrixParams");
            bool separateCameraToWorld = Items(group, "m_VectorParams").Concat(matrices)
                .Any(field => name(Number(field, "m_NameIndex")) == "unity_StereoCameraToWorld");
            bool overlappingCaptureProjection = namedCapture
                && matrices.Any(field => name(Number(field, "m_NameIndex")) == "unity_StereoMatrixP");
            if (!separateCameraToWorld && !overlappingCaptureProjection) return null;
            Require(schema != null && !schema.IsPlayer && schema.EntrySize == (schema.HasLocalKeywordArrays ? 12 : 8)
                && schema.SupportsEnvelope(envelopeVersion) && stereo && (stage == 0 || stage == 1)
                && (Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17)
                    || Number(record, "m_GpuProgramType") == (stage == 1 ? 16 : 18)),
                "Original stereo source packing requires its recognized paired vertex/pixel source schema/model");
            Require(name(Number(group, "m_NameIndex")) == "UnityStereoGlobals" && Number(group, "m_Size") == 1088,
                "Original stereo source packing requires the complete1088-byte group");
            foreach (var matrix in Items(group, "m_MatrixParams"))
                RequireValid(Number(matrix, "m_Type") == 0, "Original stereo source matrix has invalid numeric type");
            var raw = OriginalUnadmittedNativeBuffer.Read(group, name);
            var fields = new List<RuntimeBufferParameter>(); var rows = new List<StereoRowMapping>();
            int nextRow = 0;
            var edit = new BufferBindingEdit { SourceName = "UnityStereoGlobals", TargetSize = 1056 };
            foreach (var member in raw.Buffer.Members.OrderBy(member => member.Parameter.ByteOffset))
            {
                var field = member.Parameter;
                Require(!properties.ContainsKey(field.Semantic), "Original stereo source field shadows an authored property");
                bool matrix = field.MatrixRows != 0;
                bool known = matrix
                    ? MatrixOffsets.TryGetValue(field.Semantic, out int offset) && field.ByteOffset == offset && field.MatrixRows == 4 && field.ComponentCount == 4
                    : field.Semantic == "unity_StereoWorldSpaceCameraPos" && field.ByteOffset == 1024 && field.ComponentCount == 3
                        || field.Semantic == "unity_StereoScaleOffset" && field.ByteOffset == 1056 && field.ComponentCount == 4;
                Require(known && field.NumericType == UnityShaderNumericType.Float32 && field.ArrayCount == 2,
                    "Unsupported original paired stereo source semantic/layout: " + field.Semantic);
                int count = matrix ? 8 : 2;
                RequireLimit(nextRow + count <= 66, "Original paired stereo fields exceed the private1056-byte target");
                fields.Add(new RuntimeBufferParameter(field.Semantic, nextRow * 16, field.ComponentCount,
                    matrixRows: field.MatrixRows, arrayCount: field.ArrayCount, numericType: field.NumericType));
                rows.Add(new StereoRowMapping(field.ByteOffset / 16, count, nextRow));
                edit.ParameterOffsets.Add(field.Semantic, nextRow * 16);
                nextRow += count;
            }
            string alias = "_ShaderConversion_OriginalStereoSource_" + raw.Buffer.LayoutId + "_1056";
            var buffer = new RuntimeBufferPlan("UnityStereoGlobals", alias, 1056, fields.AsReadOnly(), RuntimeBufferLifetime.Draw);
            edit.TargetName = alias;
            return new LegacyStereoSourcePackingProfile
            {
                Buffer = buffer, Source = raw.Buffer, ReadableMasks = System.Array.AsReadOnly(raw.ReadableMasks),
                Rows = rows.AsReadOnly(), Edit = edit,
                copy = new OriginalStereoSourceCopyData(checked((int)Number(record, "m_BlobIndex")), stage, slot, raw.Buffer, buffer, rows)
            };
        }
    }
}
