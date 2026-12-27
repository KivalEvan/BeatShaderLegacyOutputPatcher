using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    // The original compiled report still describes an external producer. This separate
    // route uses the value already saved on each addressed Material, never _GlowInput.
    internal sealed class OrdinarySavedGlow
    {
        internal const string Name = "_Glow";
        private readonly ShaderConversionReport report;
        private readonly Dictionary<long, float> values;

        private OrdinarySavedGlow(ShaderConversionReport report, Dictionary<long, float> values)
        { this.report = report; this.values = values; }

        internal static OrdinarySavedGlow Read(ShaderConversionReport report, AssetsFileInstance assets,
            AssetsManager manager, IReadOnlyList<long> owners)
        {
            if (!report.RuntimeRequirements.Any(IsGlow) || owners.Count == 0) return null;
            var groups = report.RuntimeRequirements.Where(requirement => requirement.Kind == "NativeGlobalBuffer"
                && requirement.NativeBuffer?.Members.Any(member => !member.IsMaterialProperty && member.Parameter.Semantic == Name) == true).ToArray();
            if (groups.Length == 0 || !groups.All(IsOnlyGlowGroup)) return null;

            var values = new Dictionary<long, float>(owners.Count);
            foreach (long id in owners)
            {
                var info = assets.file.GetAssetsOfType(AssetClassID.Material).Single(item => item.PathId == id);
                var saved = Get(manager.GetBaseField(assets, info), "m_SavedProperties");
                var scalars = Items(saved, "m_Floats").Where(item => Get(item, "first").AsString == Name).ToArray();
                if (scalars.Length != 1) return null;
                foreach (string bank in new[] { "m_Colors", "m_Ints", "m_TexEnvs" })
                    if (!saved[bank].IsDummy && Items(saved, bank).Any(item => Get(item, "first").AsString == Name)) return null;
                var value = Get(scalars[0], "second").AsFloat;
                if (float.IsNaN(value) || float.IsInfinity(value)) return null;
                values.Add(id, value);
            }
            return new OrdinarySavedGlow(report, values);
        }

        internal bool Handles(ShaderConversionReport source, ShaderRuntimeRequirement requirement)
            => ReferenceEquals(source, report) && (IsGlow(requirement) || IsOnlyGlowGroup(requirement));

        private static bool IsGlow(ShaderRuntimeRequirement requirement)
            => requirement.Kind == "OriginalAuthoredGlowValue" && requirement.BindingName == Name
                && requirement.SubShaderIndex == 0 && requirement.PassIndex == 0;

        private static bool IsOnlyGlowGroup(ShaderRuntimeRequirement requirement)
        {
            if (requirement.Kind != "NativeGlobalBuffer" || requirement.SubShaderIndex != 0 || requirement.PassIndex != 0
                || requirement.BindingName != "$Globals" || requirement.NativeBuffer?.SourceBufferName != "$Globals"
                || requirement.NativeBuffer.ByteSize != 256) return false;
            var members = requirement.NativeBuffer.Members.Where(member => !member.IsMaterialProperty).ToArray();
            if (members.Length != 1) return false;
            var field = members[0].Parameter;
            return field.Semantic == Name && field.NumericType == UnityShaderNumericType.Float32 && field.ByteOffset == 100
                && field.ComponentCount == 1 && field.MatrixRows == 0 && field.ArrayCount == 0;
        }

        internal void Apply(Material copy, long pathId)
        {
            if (!values.TryGetValue(pathId, out var value) || !copy.HasProperty(Name))
                throw new NotSupportedException("Saved glow requires its exact addressed material and private Float property.");
            copy.SetFloat(Name, value);
            if (new FloatWord { Value = copy.GetFloat(Name) }.Bits != new FloatWord { Value = value }.Bits)
                throw new NotSupportedException("Unity did not retain the exact saved glow word on the private material.");
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct FloatWord
        {
            [FieldOffset(0)] internal float Value;
            [FieldOffset(0)] internal int Bits;
        }
    }
}
