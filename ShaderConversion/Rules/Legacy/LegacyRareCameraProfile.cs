using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal sealed class LegacyRareCameraProfile
    {
        internal RuntimeBufferPlan Buffer { get; }
        internal IReadOnlyList<int> ReadableMasks { get; }

        private LegacyRareCameraProfile(List<RuntimeBufferParameter> fields, int[] masks)
        {
            int signature = fields.Aggregate(0, (bits, field) => bits | (field.ByteOffset == 96 ? 1 : field.ByteOffset == 160 ? 2 : 4));
            Buffer = new RuntimeBufferPlan("UnityPerCameraRare", "_ShaderConversion_LegacyUnityPerCameraRareMono_" + signature + "_352", 352,
                fields.AsReadOnly(), RuntimeBufferLifetime.Draw);
            ReadableMasks = System.Array.AsReadOnly(masks);
        }

        internal static LegacyRareCameraProfile Create(AssetTypeValueField buffer, bool stereo, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties)
        {
            Require(!stereo, "Original rare camera matrices require a separately qualified per-eye source association for stereo");
            Require(name(Number(buffer, "m_NameIndex")) == "UnityPerCameraRare" && Number(buffer, "m_Size") == 352
                && Items(buffer, "m_VectorParams").Count == 0 && ShaderSerializationSchema.ConstantBufferStructures(buffer).Count == 0,
                "Unqualified original rare camera size, vectors or structures");
            var matrices = Items(buffer, "m_MatrixParams");
            Require(matrices.Count > 0 && matrices.Count <= 3, "Original rare camera matrix set is unsupported");
            RequireValid(matrices.Select(field => name(Number(field, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == matrices.Count,
                "Duplicate original rare camera matrix");
            var fields = new List<RuntimeBufferParameter>();
            var masks = new int[22];
            foreach (var matrix in matrices)
            {
                string semantic = name(Number(matrix, "m_NameIndex"));
                int offset = semantic == "unity_CameraProjection" ? 96 : semantic == "unity_CameraInvProjection" ? 160
                    : semantic == "unity_CameraToWorld" ? 288 : -1;
                Require(offset >= 0 && Number(matrix, "m_Index") == offset && Number(matrix, "m_Type") == 0
                    && Number(matrix, "m_RowCount") == 4 && Number(matrix, "m_ArraySize") == 0,
                    "Unqualified original rare camera matrix layout: " + semantic);
                Require(!properties.ContainsKey(semantic), "Original rare camera matrix cannot shadow an authored property: " + semantic);
                fields.Add(new RuntimeBufferParameter(semantic, offset, 4, matrixRows: 4));
                for (int row = 0; row < 4; row++) masks[offset / 16 + row] = 15;
            }
            return new LegacyRareCameraProfile(fields.OrderBy(field => field.ByteOffset).ToList(), masks);
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("OriginalRareCameraProducer", Buffer.BindingName,
                "UNFULFILLED exact original UnityPerCameraRare352 renderer/camera/pass/draw producer. Copy the complete original source group including undeclared and unread words. Preserve the exact Float32 unity_CameraProjection, unity_CameraInvProjection and unity_CameraToWorld matrices that are declared, their stored rows, projection convention, source camera/view/target orientation and draw lifetime. These names do not authorize deriving a GPU projection, inverse or camera transform from a target Camera. Preserve every original instruction and matrix read; do not infer matrix equivalence, transpose, reconstruct, supply identities/defaults, or bind host same-named globals. This MONO source profile proves no stereo camera association, producer, native service or runtime admission.", subshader, pass);
    }
}
