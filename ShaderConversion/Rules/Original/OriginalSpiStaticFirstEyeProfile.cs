using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class OriginalSpiStaticFirstEyeProfile
    {
        internal static bool SameChannelEnvelope(UnityProgram mono, UnityProgram stereo)
        {
            // Native field/binding bodies differ only through the separately proved complete metadata roles.
            // Preserve the complete source-map/channel prefix and fixed envelope header across the pair.
            // Each original code prologue is retained independently; no meaning is inferred for differing opaque prologue words.
            int channels = BitConverter.ToInt32(mono.Bindings, 4), other = BitConverter.ToInt32(stereo.Bindings, 4);
            return channels == other && mono.Version == stereo.Version && mono.Header.SequenceEqual(stereo.Header)
                && mono.Bindings.Take(checked(8 + channels * 8)).SequenceEqual(stereo.Bindings.Take(checked(8 + other * 8)));
        }

        internal static OriginalStaticFirstEyePlan Read(AssetTypeValueField monoRecord, OriginalSpiSourceLayout mono,
            AssetTypeValueField stereoRecord, OriginalSpiSourceLayout stereo, Func<long, string> name)
        {
            var maps = ReadFields(monoRecord, mono, stereoRecord, stereo, name);
            try { return new OriginalStaticFirstEyePlan(mono.Plan, stereo.Plan, maps); }
            catch (ArgumentException error) { throw new UnsupportedShaderException("Static first-eye native field contract: " + error.Message); }
        }

        internal static IReadOnlyList<OriginalStaticFirstEyeField> ReadFields(AssetTypeValueField monoRecord, OriginalSpiSourceLayout mono,
            AssetTypeValueField stereoRecord, OriginalSpiSourceLayout stereo, Func<long, string> name)
        {
            var maps = new List<OriginalStaticFirstEyeField>();
            var consumed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var source in mono.Buffers)
            {
                string semantic = source.Layout.SourceBufferName;
                var target = stereo.Buffers.SingleOrDefault(b => b.Layout.SourceBufferName == semantic);
                if (target != null && source.Layout.LayoutId == target.Layout.LayoutId)
                {
                    Require(source.Layout.LayoutId == target.Layout.LayoutId,
                        "Static first-eye pair changes a complete non-eye native group");
                    var a = Items(monoRecord, "m_ConstantBuffers").Single(g => name(Number(g, "m_NameIndex")) == semantic);
                    var b = Items(stereoRecord, "m_ConstantBuffers").Single(g => name(Number(g, "m_NameIndex")) == semantic);
                    RequirePreserved(a.WriteToByteArray(false).SequenceEqual(b.WriteToByteArray(false)),
                        "Static first-eye pair changes non-eye serialized group metadata");
                    foreach (var field in source.Layout.Members.Select(m => m.Parameter))
                        maps.Add(new OriginalStaticFirstEyeField(source.Register, field.ByteOffset / 16, target.Register,
                            field.ByteOffset / 16, Math.Max(1, field.MatrixRows) * Math.Max(1, field.ArrayCount),
                            ((1 << field.ComponentCount) - 1) << (field.ByteOffset % 16 / 4)));
                    consumed.Add(semantic); continue;
                }
                Require(semantic == "UnityPerFrame" || semantic == "UnityPerCamera" || semantic == "UnityPerCameraRare",
                    "Static first-eye pair has an unmatched native source group");
                var camera = stereo.Buffers.SingleOrDefault(b => b.Layout.SourceBufferName == "UnityStereoGlobals");
                Require(camera != null && camera.Layout.ByteSize == 1088,
                    "Static first-eye pair lacks its complete original stereo group");
                Require(source.Layout.ByteSize == (semantic == "UnityPerFrame" ? 368 : semantic == "UnityPerCamera" ? 144 : 352),
                    "Static first-eye pair has an unqualified original frame/camera extent");
                foreach (var field in source.Layout.Members.Select(m => m.Parameter))
                {
                    string paired; int offset, rows, components;
                    if (semantic == "UnityPerFrame" && field.Semantic == "unity_MatrixVP")
                    { paired = "unity_StereoMatrixVP"; offset = 384; rows = 4; components = 4; Require(field.ByteOffset == 272, "Static first-eye VP source offset differs"); }
                    else if (semantic == "UnityPerFrame" && field.Semantic == "glstate_matrix_projection")
                    { paired = "unity_StereoMatrixP"; offset = 0; rows = 4; components = 4; Require(field.ByteOffset == 80, "Static first-eye projection source offset differs"); }
                    else if (semantic == "UnityPerFrame" && field.Semantic == "unity_MatrixV")
                    { paired = "unity_StereoMatrixV"; offset = 128; rows = 4; components = 4; Require(field.ByteOffset == 144, "Static first-eye view source offset differs"); }
                    else if (semantic == "UnityPerFrame" && field.Semantic == "unity_MatrixInvV")
                    { paired = "unity_StereoMatrixInvV"; offset = 256; rows = 4; components = 4; Require(field.ByteOffset == 208, "Static first-eye inverse view source offset differs"); }
                    else if (semantic == "UnityPerFrame" && field.Semantic == "glstate_lightmodel_ambient")
                    {
                        var common = target?.Layout.Members.Select(member => member.Parameter).SingleOrDefault(parameter => parameter.Semantic == field.Semantic);
                        Require(target != null && target.Layout.ByteSize == 96 && field.NumericType == UnityShaderNumericType.Float32
                            && field.ArrayCount == 0 && field.MatrixRows == 0 && field.ComponentCount == 4 && field.ByteOffset == 0
                            && common != null && common.NumericType == field.NumericType && common.ArrayCount == 0
                            && common.MatrixRows == 0 && common.ComponentCount == 4 && common.ByteOffset == 0,
                            "Static first-eye ambient field lacks its exact retained stereo frame layout");
                        maps.Add(new OriginalStaticFirstEyeField(source.Register, 0, target.Register, 0, 1, 15));
                        consumed.Add(semantic); continue;
                    }
                    else if (semantic == "UnityPerCameraRare" && field.Semantic == "unity_CameraProjection")
                    { paired = "unity_StereoCameraProjection"; offset = 512; rows = 4; components = 4; Require(field.ByteOffset == 96, "Static first-eye projection source offset differs"); }
                    else if (semantic == "UnityPerCameraRare" && field.Semantic == "unity_CameraInvProjection")
                    { paired = "unity_StereoCameraInvProjection"; offset = 640; rows = 4; components = 4; Require(field.ByteOffset == 160, "Static first-eye inverse projection source offset differs"); }
                    else if (semantic == "UnityPerCameraRare" && field.Semantic == "unity_CameraToWorld")
                    { paired = "unity_StereoCameraToWorld"; offset = 896; rows = 4; components = 4; Require(field.ByteOffset == 288, "Static first-eye camera-to-world source offset differs"); }
                    else if (semantic == "UnityPerCamera" && field.Semantic == "_WorldSpaceCameraPos")
                    { paired = "unity_StereoWorldSpaceCameraPos"; offset = 1024; rows = 0; components = 3; Require(field.ByteOffset == 64, "Static first-eye camera source offset differs"); }
                    else if (semantic == "UnityPerCamera")
                    {
                        // The ordinary camera vectors remain in their original named group.
                        // Removing the camera-position row shifts only the four following vectors.
                        string[] vectors = { "_Time", "_SinTime", "_CosTime", "unity_DeltaTime", "_ProjectionParams", "_ScreenParams", "_ZBufferParams", "unity_OrthoParams" };
                        int index = System.Array.IndexOf(vectors, field.Semantic);
                        int sourceOffset = index < 4 ? index * 16 : (index + 1) * 16;
                        var common = target?.Layout.Members.Select(member => member.Parameter).SingleOrDefault(parameter => parameter.Semantic == field.Semantic);
                        Require(index >= 0 && target != null && target.Layout.ByteSize == 128 && field.NumericType == UnityShaderNumericType.Float32
                            && field.ArrayCount == 0 && field.MatrixRows == 0 && field.ComponentCount == 4 && field.ByteOffset == sourceOffset
                            && common != null && common.NumericType == field.NumericType && common.ArrayCount == 0
                            && common.MatrixRows == 0 && common.ComponentCount == 4 && common.ByteOffset == index * 16,
                            "Static first-eye shared camera vector lacks its exact corresponding layout");
                        maps.Add(new OriginalStaticFirstEyeField(source.Register, field.ByteOffset / 16,
                            target.Register, common.ByteOffset / 16, 1, 15));
                        consumed.Add(semantic); continue;
                    }
                    else throw new UnsupportedShaderException("Static first-eye pair has an unqualified frame/camera field");
                    var destination = camera.Layout.Members.Select(m => m.Parameter).SingleOrDefault(f => f.Semantic == paired);
                    Require(destination != null && field.NumericType == UnityShaderNumericType.Float32 && field.ArrayCount == 0
                        && field.MatrixRows == rows && field.ComponentCount == components
                        && destination.NumericType == field.NumericType && destination.ArrayCount == 2
                        && destination.MatrixRows == rows && destination.ComponentCount == components && destination.ByteOffset == offset,
                        "Static first-eye pair lacks its exact complete corresponding stereo field");
                    maps.Add(new OriginalStaticFirstEyeField(source.Register, field.ByteOffset / 16, camera.Register,
                        destination.ByteOffset / 16, Math.Max(1, rows), (1 << components) - 1, Math.Max(1, rows)));
                }
                consumed.Add("UnityStereoGlobals");
            }
            var sourceArrays = mono.InstanceArrays ?? System.Array.Empty<OriginalInstanceSourceArray>();
            var targetArrays = stereo.InstanceArrays ?? System.Array.Empty<OriginalInstanceSourceArray>();
            Require(sourceArrays.Count == targetArrays.Count && sourceArrays.All(a => a.Layout.UsesStaticIndices && a.Layout.Metadata != null)
                && targetArrays.All(a => a.Layout.UsesStaticIndices && a.Layout.Metadata != null),
                "Static first-eye array correspondence requires complete original static-address metadata");
            foreach (var source in sourceArrays)
            {
                var target = targetArrays.SingleOrDefault(a => a.SourceBufferName == source.SourceBufferName);
                Require(target != null, "Static first-eye source array has no retained stereo owner");
                var a = Items(monoRecord, "m_ConstantBuffers").Single(g => name(Number(g, "m_NameIndex")) == source.SourceBufferName);
                var b = Items(stereoRecord, "m_ConstantBuffers").Single(g => name(Number(g, "m_NameIndex")) == source.SourceBufferName);
                RequirePreserved(a.WriteToByteArray(false).SequenceEqual(b.WriteToByteArray(false)),
                    "Static first-eye pair changes original typed static-array metadata");
                var metadata = source.Layout.Metadata;
                Require(metadata.ElementStrideBytes == target.Layout.Metadata.ElementStrideBytes
                    && metadata.DeclaredMasks.SequenceEqual(target.Layout.Metadata.DeclaredMasks),
                    "Static first-eye source arrays disagree on their complete original field occupancy");
                for (int element = 0; element < 2; element++)
                foreach (var field in metadata.Fields)
                {
                    int offset = element * metadata.ElementStrideBytes + field.ByteOffset;
                    maps.Add(new OriginalStaticFirstEyeField(source.Register, offset / 16, target.Register, offset / 16,
                        System.Math.Max(1, field.MatrixRows), ((1 << field.ComponentCount) - 1) << (offset % 16 / 4)));
                }
            }
            Require(stereo.Buffers.All(b => consumed.Contains(b.Layout.SourceBufferName)),
                "Static first-eye pair has an unmatched stereo native group");
            Require(mono.Textures.Count == stereo.Textures.Count && mono.Textures.Zip(stereo.Textures, (a, b) =>
                a.BindingName == b.BindingName && a.Register == b.Register && a.UnityDimension == b.UnityDimension
                && a.SamplerRegister == b.SamplerRegister).All(same => same)
                && mono.Samplers.Count == stereo.Samplers.Count && mono.Samplers.Zip(stereo.Samplers,
                    (a, b) => a.Register == b.Register && a.Descriptor == b.Descriptor).All(same => same),
                "Static first-eye pair changes original resource or sampler identity");
            return maps.AsReadOnly();
        }
    }
}
