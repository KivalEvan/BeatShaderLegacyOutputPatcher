using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class OriginalStaticStereoSourceProfile
    {
        internal static IReadOnlyList<OriginalStaticFirstEyeField> Read(IReadOnlyList<OriginalSpsSourceBuffer> mono,
            IReadOnlyList<OriginalSpsSourceBuffer> stereo, IReadOnlyList<OriginalSpsSourceTexture> monoTextures,
            IReadOnlyList<OriginalSpsSourceTexture> stereoTextures)
        {
            Require(mono.Count == stereo.Count && mono.All(b => b.Layout.SourceBufferName != "UnityStereoGlobals")
                && stereo.All(b => b.Layout.SourceBufferName != "UnityStereoGlobals"),
                "Static stereo source pair requires complete non-eye native groups");
            var fields = new List<OriginalStaticFirstEyeField>();
            foreach (var source in mono)
            {
                string name = source.Layout.SourceBufferName;
                var target = stereo.SingleOrDefault(b => b.Layout.SourceBufferName == name);
                Require(target != null, "Static stereo source pair changes native group identity");
                if (source.Layout.LayoutId == target.Layout.LayoutId)
                {
                    foreach (var field in source.Layout.Members.Select(m => m.Parameter))
                        fields.Add(new OriginalStaticFirstEyeField(source.Register, field.ByteOffset / 16, target.Register,
                            field.ByteOffset / 16, Math.Max(1, field.MatrixRows) * Math.Max(1, field.ArrayCount),
                            ((1 << field.ComponentCount) - 1) << (field.ByteOffset % 16 / 4)));
                    continue;
                }
                Require(name == "UnityPerCamera" && source.Layout.ByteSize == 144 && target.Layout.ByteSize == 128
                    && source.Layout.Members.Count == target.Layout.Members.Count,
                    "Static stereo source pair has an unqualified native layout change");
                string[] vectors = { "_Time", "_SinTime", "_CosTime", "unity_DeltaTime", "_ProjectionParams", "_ScreenParams", "_ZBufferParams", "unity_OrthoParams" };
                foreach (var field in source.Layout.Members.Select(m => m.Parameter))
                {
                    int index = System.Array.IndexOf(vectors, field.Semantic);
                    var other = target.Layout.Members.Select(m => m.Parameter).SingleOrDefault(p => p.Semantic == field.Semantic);
                    Require(index >= 0 && field.NumericType == UnityShaderNumericType.Float32 && field.ArrayCount == 0
                        && field.MatrixRows == 0 && field.ComponentCount == 4 && field.ByteOffset == (index < 4 ? index : index + 1) * 16
                        && other != null && other.NumericType == field.NumericType && other.ArrayCount == 0
                        && other.MatrixRows == 0 && other.ComponentCount == 4 && other.ByteOffset == index * 16,
                        "Static stereo source pair lacks an exact corresponding camera vector");
                    fields.Add(new OriginalStaticFirstEyeField(source.Register, field.ByteOffset / 16, target.Register, other.ByteOffset / 16, 1, 15));
                }
            }
            Require(monoTextures.Count == stereoTextures.Count && monoTextures.Zip(stereoTextures, (a, b) => a.BindingName == b.BindingName
                && a.Register == b.Register && a.UnityDimension == b.UnityDimension && a.SamplerRegister == b.SamplerRegister).All(same => same),
                "Static stereo source pair changes resource or sampler identity");
            return fields.AsReadOnly();
        }
    }
}
