using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class LegacyPanoramicToggleProfile
    {
        internal static bool IsCandidate(AssetTypeValueField record, Func<long, string> name, string version, int stage)
            => version == "2018.1.6f1" && stage == 1 && Number(record, "m_GpuProgramType") == 15
                && Items(record, "m_ConstantBuffers").Any(g => name(Number(g, "m_NameIndex")) == "$Globals"
                    && Items(g, "m_VectorParams").Any(f => name(Number(f, "m_NameIndex")) == "_MirrorOnBack" && Number(f, "m_Type") == 2));

        internal static RuntimeNativeBufferPlan Read(AssetTypeValueField group, AssetTypeValueField record,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, byte[] program)
        {
            Require(name(Number(group, "m_NameIndex")) == "$Globals" && Number(group, "m_Size") == 112
                && Items(group, "m_MatrixParams").Count == 0 && Items(group, "m_StructParams").Count == 0,
                "Unqualified original panoramic Globals group");
            var fields = Items(group, "m_VectorParams");
            string[] semantics = { "_Rotation", "_MirrorOnBack", "_ImageType", "_Layout" };
            int[] offsets = { 84, 88, 92, 96 }, numericTypes = { 0, 2, 1, 1 }, propertyTypes = { 3, 2, 2, 2 };
            Require(fields.Count == semantics.Length, "Unqualified original panoramic field count");
            for (int i = 0; i < fields.Count; i++)
            {
                var field = fields[i];
                Require(name(Number(field, "m_NameIndex")) == semantics[i] && Number(field, "m_Index") == offsets[i]
                    && Number(field, "m_Type") == numericTypes[i] && Number(field, "m_Dim") == 1 && Number(field, "m_ArraySize") == 0,
                    "Unqualified original panoramic field layout");
                Require(properties.TryGetValue(semantics[i], out var property) && Number(property, "m_Type") == propertyTypes[i],
                    "Panoramic toggle requires its original authored property types");
            }
            var bindings = Items(record, "m_ConstantBufferBindings").Where(b => name(Number(b, "m_NameIndex")) == "$Globals").ToArray();
            RequireValid(bindings.Length == 1, "Panoramic Globals needs one original binding");
            var proof = DxbcPanoramicToggleProof.Validate(program, checked((int)Number(bindings[0], "m_Index")));
            RequireProgram(proof.RejectionKind, "Panoramic toggle: " + string.Join("; ", proof.Diagnostics));
            return new RuntimeNativeBufferPlan("$Globals", 112, semantics.Select((semantic, i) =>
                new RuntimeNativeBufferMember(new RuntimeBufferParameter(semantic, offsets[i], 1,
                    numericType: (UnityShaderNumericType)numericTypes[i]), false,
                    "UNFULFILLED whole original panoramic draw bits and authored property/default/renderer overrides. "
                    + "Preserve the raw Bool32 _MirrorOnBack word: zero is false and any set bit is true in the unchanged MOVC. "
                    + "No Boolean normalization, Float32 conversion, guessed producer, host default or native admission is supplied. "
                    + "Retain all source group words and padding, including undeclared lanes.")).ToList().AsReadOnly());
        }
    }
}
