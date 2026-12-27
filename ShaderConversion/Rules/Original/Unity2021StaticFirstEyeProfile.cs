using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class Unity2021StaticFirstEyeProfile
    {
        internal static Original2021StaticFirstEyePlan Read(Unity2021OriginalSourceLayout mono, Unity2021OriginalSourceLayout stereo)
        {
            if (mono.Plan.Stage == 0 || stereo.Plan.Stage == 0) return ReadPixel(mono, stereo);
            Require(mono.Buffers.Count == 2 && stereo.Buffers.Count == 2 && mono.Textures.Count == 0 && stereo.Textures.Count == 0,
                "Static first-eye source excludes mixed/private groups and resources");
            void Draw(Unity2021OriginalSourceLayout layout)
            {
                var draw = layout.Buffers.SingleOrDefault(b => b.BindingName == "UnityPerDraw");
                Require(draw != null && draw.Register == 0 && draw.VariantByteSize == 176 && (draw.CommonByteSize == 0 || draw.CommonByteSize == 176)
                    && draw.Fields.Any(f => f.BindingName == "unity_ObjectToWorld")
                    && draw.Fields.All(f => Matrix(f, f.BindingName == "unity_ObjectToWorld" ? 0 : 64, 0, true)
                        && (f.BindingName == "unity_ObjectToWorld" || f.BindingName == "unity_WorldToObject")),
                    "Static first-eye source requires its canonical complete object matrix layout");
            }
            Draw(mono); Draw(stereo);
            var frame = mono.Buffers.SingleOrDefault(b => b.BindingName == "UnityPerFrame");
            var camera = stereo.Buffers.SingleOrDefault(b => b.BindingName == "UnityStereoGlobals");
            Require(frame != null && frame.Register == 1 && frame.VariantByteSize == 368 && frame.CommonByteSize == 0 && frame.Fields.Count == 1
                && frame.Fields[0].BindingName == "unity_MatrixVP" && Matrix(frame.Fields[0], 272, 0)
                && camera != null && camera.Register == 1 && camera.VariantByteSize == 1088 && camera.CommonByteSize == 0 && camera.Fields.Count == 1
                && camera.Fields[0].BindingName == "unity_StereoMatrixVP" && Matrix(camera.Fields[0], 384, 2),
                "Static first-eye source requires exact canonical MONO/paired VP metadata");
            return new Original2021StaticFirstEyePlan(mono.Plan, stereo.Plan);
        }

        private static Original2021StaticFirstEyePlan ReadPixel(Unity2021OriginalSourceLayout mono, Unity2021OriginalSourceLayout stereo)
        {
            Require(mono.Plan.Stage == 0 && stereo.Plan.Stage == 0, "Static first-eye player pair requires matching stages");
            var maps = new List<OriginalStaticFirstEyeField>();
            var consumed = new HashSet<string>(StringComparer.Ordinal);
            var cameraVectors = new[] { "_Time", "_SinTime", "_CosTime", "unity_DeltaTime", "_ProjectionParams", "_ScreenParams", "_ZBufferParams", "unity_OrthoParams" };
            bool Same(Original2021SourceField a, Original2021SourceField b) => a.BindingName == b.BindingName && a.Common == b.Common
                && a.UnityNumericType == b.UnityNumericType && a.Rows == b.Rows && a.Columns == b.Columns
                && a.ArrayElements == b.ArrayElements && a.ByteOffset == b.ByteOffset && a.StructureName == b.StructureName
                && a.StructureByteOffset == b.StructureByteOffset && a.StructureElements == b.StructureElements && a.StructureStrideBytes == b.StructureStrideBytes;
            foreach (var source in mono.Buffers)
            {
                var target = stereo.Buffers.SingleOrDefault(b => b.BindingName == source.BindingName);
                if (source.BindingName == "UnityPerCamera" && (target == null || target.VariantByteSize == 128))
                {
                    var camera = stereo.Buffers.SingleOrDefault(b => b.BindingName == "UnityStereoGlobals");
                    Require(source.VariantByteSize == 144 && (source.CommonByteSize == 0 || source.CommonByteSize == 144)
                        && source.Fields.All(field => field.StructureName == null)
                        && (target == null || target.VariantByteSize == 128 && target.CommonByteSize == source.CommonByteSize),
                        "Static first-eye player camera composition differs from its original extents");
                    var ordinary = new List<Original2021SourceField>();
                    foreach (var field in source.Fields)
                    {
                        if (Vector(field, "_WorldSpaceCameraPos", 64, 0))
                        {
                            Require(camera != null && camera.VariantByteSize == 1088 && camera.CommonByteSize == 0
                                && camera.Fields.Count == 1 && Vector(camera.Fields[0], "unity_StereoWorldSpaceCameraPos", 1024, 2),
                                "Static first-eye player pixel lacks its complete canonical camera-position pair");
                            maps.Add(new OriginalStaticFirstEyeField(source.Register, 4, camera.Register, 64, 1, 7, 1));
                            consumed.Add(camera.BindingName);
                            continue;
                        }
                        int index = System.Array.IndexOf(cameraVectors, field.BindingName);
                        int offset = index < 4 ? index * 16 : (index + 1) * 16;
                        var counterpart = target?.Fields.SingleOrDefault(candidate => candidate.BindingName == field.BindingName);
                        Require(index >= 0 && target != null && counterpart != null && field.UnityNumericType == 0
                            && field.Rows == 1 && field.Columns == 4 && field.ArrayElements == 0 && field.ByteOffset == offset
                            && counterpart.Common == field.Common && counterpart.UnityNumericType == 0 && counterpart.Rows == 1
                            && counterpart.Columns == 4 && counterpart.ArrayElements == 0 && counterpart.StructureName == null
                            && counterpart.ByteOffset == (index < 4 ? offset : offset - 16),
                            "Static first-eye player camera vector lacks its exact original composed association");
                        maps.Add(new OriginalStaticFirstEyeField(source.Register, offset / 16, target.Register,
                            counterpart.ByteOffset / 16, 1, 15));
                        ordinary.Add(counterpart);
                    }
                    Require(target == null || target.Fields.Count == ordinary.Count,
                        "Static first-eye player camera composition has unmatched target fields");
                    if (target != null) consumed.Add(target.BindingName);
                    continue;
                }
                if (target != null)
                {
                    Require(source.Register == target.Register && source.VariantByteSize == target.VariantByteSize
                        && source.CommonByteSize == target.CommonByteSize && source.Fields.Count == target.Fields.Count
                        && source.Fields.Zip(target.Fields, Same).All(same => same) && source.Fields.All(f => f.StructureName == null),
                        "Static first-eye player pair changes a complete non-eye native group");
                    foreach (var field in source.Fields)
                        maps.Add(new OriginalStaticFirstEyeField(source.Register, field.ByteOffset / 16, target.Register,
                            field.ByteOffset / 16, field.Rows * Math.Max(1, field.ArrayElements), ((1 << field.Columns) - 1) << (field.ByteOffset % 16 / 4)));
                    consumed.Add(target.BindingName); continue;
                }
                throw new UnsupportedShaderException("Static first-eye player pair has an unmatched original native group");
            }
            Require(stereo.Buffers.All(b => consumed.Contains(b.BindingName))
                && mono.Textures.Count == stereo.Textures.Count && mono.Textures.Zip(stereo.Textures, (a, b) =>
                    a.BindingName == b.BindingName && a.Register == b.Register && a.UnityDimension == b.UnityDimension
                    && a.SamplerRegister == b.SamplerRegister).All(same => same),
                "Static first-eye player pair changes original native groups or resource identities");
            try { return new Original2021StaticFirstEyePlan(new OriginalStaticFirstEyePlan(mono.Plan, stereo.Plan, maps)); }
            catch (ArgumentException error) { throw new UnsupportedShaderException("Static first-eye player field contract: " + error.Message); }
        }

        private static bool Vector(Original2021SourceField field, string name, int offset, int array)
            => field.BindingName == name && !field.Common && field.UnityNumericType == 0 && field.Rows == 1 && field.Columns == 3
                && field.ByteOffset == offset && field.ArrayElements == array && field.StructureName == null;
        private static bool Matrix(Original2021SourceField field, int offset, int array, bool allowCommon = false)
            => (allowCommon || !field.Common) && field.UnityNumericType == 0 && field.Rows == 4 && field.Columns == 4
                && field.ByteOffset == offset && field.ArrayElements == array && field.StructureName == null;
    }
}
