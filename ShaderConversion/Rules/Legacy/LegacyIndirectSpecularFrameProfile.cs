using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // This sparse native lighting group cannot use the camera-only frame producer.
    internal sealed class LegacyIndirectSpecularFrameProfile
    {
        private const string Color = "unity_IndirectSpecColor";
        internal RuntimeBufferPlan Buffer { get; }
        internal IReadOnlyList<int> ReadableMasks { get; }
        private readonly string sourceVersion;

        private LegacyIndirectSpecularFrameProfile(string version, bool stereo)
        {
            sourceVersion = version;
            var size = stereo ? 96 : 368;
            var alias = "_ShaderConversion_LegacyIndirectSpecularFrame" + version.Replace(".", "_").Replace("f1", "")
                + (stereo ? "_Sps_" : "_Mono_") + size;
            Buffer = new RuntimeBufferPlan("UnityPerFrame", alias, size,
                new[] { new RuntimeBufferParameter(Color, 64, 4) }, RuntimeBufferLifetime.Draw);
            var masks = new int[size / 16];
            masks[4] = 15;
            ReadableMasks = System.Array.AsReadOnly(masks);
        }

        internal static LegacyIndirectSpecularFrameProfile CreateIfPresent(AssetTypeValueField buffer,
            AssetTypeValueField record, int stage, bool stereo, string version, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties, ShaderSerializationSchema schema, int envelopeVersion)
        {
            var vectors = Items(buffer, "m_VectorParams");
            if (!vectors.Any(p => name(Number(p, "m_NameIndex")) == Color)) return null;
            Require(version == "2018.1.6f1" || version == "2019.3.1f1" || version == "2019.3.2f1" || version == "2019.3.15f1" || version == "2019.4.28f1"
                || LegacyVertexSourceShape.IsGlobalSource(schema, envelopeVersion, record, stage),
                "Indirect specular frame layout lacks a qualified source schema and envelope");
            Require(stage == 0 && Number(record, "m_GpuProgramType") == 17
                && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == 227,
                "Unqualified original indirect specular frame stage/model/tier/requirements");
            Require(name(Number(buffer, "m_NameIndex")) == "UnityPerFrame" && Number(buffer, "m_Size") == (stereo ? 96 : 368)
                && Items(buffer, "m_MatrixParams").Count == 0 && Items(buffer, "m_StructParams").Count == 0 && vectors.Count == 1,
                "Unqualified original indirect specular frame fields/size");
            var color = vectors[0];
            Require(Number(color, "m_Index") == 64 && Number(color, "m_Type") == 0 && Number(color, "m_Dim") == 4
                && Number(color, "m_ArraySize") == 0 && !properties.ContainsKey(Color),
                "Unqualified original indirect specular color field");
            return new LegacyIndirectSpecularFrameProfile(version, stereo);
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("LegacyIndirectSpecularFrameProducer", Buffer.BindingName,
                "UNFULFILLED Unity " + sourceVersion + " original draw/camera/probe indirect-specular frame producer. Copy the complete original "
                + Buffer.ByteSize + "-byte UnityPerFrame group to this draw-lifetime alias, preserving every raw word, including undeclared fields, unread components and padding. "
                + "Retain the original Float32 unity_IndirectSpecColor at byte64 and its source encoding, intensity, camera/probe assignment and native/material/renderer resolution. "
                + "For SPS preserve the original shared source value; do not invent per-eye colors. Host camera matrices, URP ambient/probe values, reconstructed lighting, gamma changes and zero/default colors do not fulfill this contract. "
                + "Original fragment arithmetic, material inputs, resources, pass scheduling and targets remain unchanged obligations. No native producer, value writer or runtime admission is supplied.", subshader, pass);
    }
}
