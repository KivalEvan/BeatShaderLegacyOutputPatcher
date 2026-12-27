using System;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;
using UnityEngine.Rendering;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    // A current-URP resource value on a private Material, never a replacement native bank.
    internal sealed class PreparedCaptureTexelSize
    {
        private readonly ShaderConversionReport report;
        private readonly PreviewNullableStaticCaptureGroups groups;
        internal readonly string Name, PropertyMetadataSha256;
        private PreparedCaptureTexelSize(ShaderConversionReport report, PreviewNullableStaticCaptureGroups groups,
            string name, string propertyHash)
        { this.report = report; this.groups = groups; Name = name; PropertyMetadataSha256 = propertyHash; }

        internal bool Supplies(PreviewMonoShaderContract contract)
            => ReferenceEquals(contract?.Report, report) && groups.SuppliesNativeCaptureTexelSize(contract);
        internal bool SuppliesSource(PreviewMonoShaderContract contract)
            => ReferenceEquals(contract?.Report, report) && ReadRetainedCaptureTexelSizeField(contract)?.Name == Name;

        internal static PreparedCaptureTexelSize Append(AssetTypeValueField original, AssetTypeValueField projected,
            ShaderConversionReport report, PreviewNullableStaticCaptureGroups groups, PreviewCameraCapturePlan capture,
            string version, bool bigEndian)
        {
            string name = groups?.NativeCaptureTexelSizeName;
            if (name == null) return null;
            if (bigEndian || PreviewCameraCaptureArtifact.Hash(original.WriteToByteArray(bigEndian)) != groups.SourceShaderSha256)
                throw new NotSupportedException("Current capture texel size needs its exact little-endian source Shader.");
            RequireSource(original, report, capture, name, version);
            var originalProperties = Items(Get(Get(original, "m_ParsedForm"), "m_PropInfo"), "m_Props");
            var properties = Get(Get(Get(projected, "m_ParsedForm"), "m_PropInfo"), "m_Props");
            var array = properties.TemplateField.IsArray ? properties : Get(properties, "Array");
            if (originalProperties.Any(property => Get(property, "m_Name").AsString == name)
                || array.Children.Any(property => Get(property, "m_Name").AsString == name))
                throw new NotSupportedException("Current capture texel size cannot replace an authored or private property.");
            var textures = array.Children.Where(property => Get(property, "m_Name").AsString == capture.TextureName).ToArray();
            if (textures.Length != 1 || Get(textures[0], "m_Type").AsInt != 4
                || Get(textures[0], "m_Flags").AsUInt != 1
                || Get(Get(textures[0], "m_DefTexture"), "m_TexDim").AsInt != capture.TextureDimension)
                throw new NotSupportedException("Current capture texel size needs the exact private capture texture declaration.");
            var before = array.Children.Select(property => property.WriteToByteArray(bigEndian)).ToArray();
            var addition = ValueBuilder.DefaultValueFieldFromArrayTemplate(array.TemplateField);
            var schema = new[] { "m_Name", "m_Description", "m_Attributes", "m_Type", "m_Flags", "m_DefValue[0]", "m_DefValue[1]", "m_DefValue[2]", "m_DefValue[3]", "m_DefTexture" };
            if (!addition.Children.Select(field => field.FieldName).SequenceEqual(schema)
                || !Get(addition, "m_DefTexture").Children.Select(field => field.FieldName).SequenceEqual(new[] { "m_DefaultName", "m_TexDim" }))
                throw new NotSupportedException("Unsupported current capture vector property schema.");
            Get(addition, "m_Name").AsString = Get(addition, "m_Description").AsString = name;
            Get(addition, "m_Type").AsInt = 1; Get(addition, "m_Flags").AsUInt = 1;
            foreach (string component in new[] { "m_DefValue[0]", "m_DefValue[1]", "m_DefValue[2]", "m_DefValue[3]" })
                Get(addition, component).AsFloat = 0;
            Get(Get(addition, "m_DefTexture"), "m_DefaultName").AsString = "";
            Get(Get(addition, "m_DefTexture"), "m_TexDim").AsInt = 1;
            array.Children.Add(addition);
            array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(array.Children.Count));
            if (!before.Select((bytes, index) => bytes.SequenceEqual(array.Children[index].WriteToByteArray(bigEndian))).All(equal => equal))
                throw new System.IO.InvalidDataException("Current capture vector declaration changed a pre-existing property.");
            return new PreparedCaptureTexelSize(report, groups, name, PreviewCameraCaptureArtifact.Hash(addition.WriteToByteArray(bigEndian)));
        }

        internal void ValidateDeclaration(Shader shader)
        {
            int index = shader ? shader.FindPropertyIndex(Name) : -1;
            if (index < 0 || shader.GetPropertyType(index) != ShaderPropertyType.Vector
                || (shader.GetPropertyFlags(index) & ShaderPropertyFlags.HideInInspector) == 0)
                throw new NotSupportedException("Current capture texel size lost its explicit private Vector declaration.");
        }

        private static void RequireSource(AssetTypeValueField tree, ShaderConversionReport report,
            PreviewCameraCapturePlan capture, string name, string version)
        {
            var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            var passes = CurrentNamedCaptureCameraProof.HasIsolatedCaptureSource(subs) ? Items(subs[0], "m_Passes") : null;
            if (capture == null || capture.SourceCapturePass != 0 || capture.SourceOrdinaryPass != 1 || capture.DerivativeOrdinaryPass != 0
                || passes == null || passes.Count != 2 || Number(passes[0], "m_Type") != 2 || Number(passes[0], "m_ProgramMask") != 0
                || Number(passes[1], "m_Type") != 0 || Number(passes[1], "m_ProgramMask") != 6
                || PreviewCameraCaptureArtifact.Hash(passes[0].WriteToByteArray(false)) != capture.CapturePassSha256
                || PreviewCameraCaptureArtifact.Hash(passes[1].WriteToByteArray(false)) != capture.OrdinaryPassSha256
                || (capture.Named ? Get(passes[0], "m_TextureName").AsString != capture.TextureName
                    : Get(passes[0], "m_TextureName").AsString.Length != 0 || capture.TextureName != "_GrabTexture"))
                throw new NotSupportedException("Current capture texel size needs the exact initial capture/default binding and sole continuation.");
            var programs = ShaderProgramLayout.Read(tree, ShaderSerializationSchema.Read(tree).EntrySize, version, true).TargetPrograms.ToArray();
            CurrentUrpForwardAdapterProof.VerifyStructuralReplay(tree, report, version, programs);
            var properties = ReadCaptureVariantProperties(tree);
            var descriptors = report.RuntimeRequirements.Where(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex == 1
                && requirement.BindingName == "$Globals" && requirement.NativeBuffer?.Members.Any(member => member.Parameter.Semantic == name) == true)
                .Select(requirement => requirement.NativeBuffer).ToArray();
            if (descriptors.Length == 0) throw new NotSupportedException("Current capture texel size has no complete source native-bank descriptor.");
            var matched = new bool[descriptors.Length]; int occurrences = 0;
            var pass = passes[1]; var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            string Name(long index) => names[index];
            foreach (var occurrence in report.StructuralStageOccurrences.Stages.Where(value => value.SubShaderIndex == 0 && value.PassIndex == 1))
            {
                string stage = occurrence.Stage == "Vertex" ? "progVertex" : occurrence.Stage == "Fragment" ? "progFragment" : null;
                if (stage == null) throw new NotSupportedException("Current capture vector supports the complete vertex/fragment pipeline only.");
                var records = Items(Get(pass, stage), "m_SubPrograms");
                var original = records[occurrence.OriginalRecordIndex]; var added = records[occurrence.AddedRecordIndex];
                var candidates = Items(added, "m_ConstantBuffers").Where(group => Name(Number(group, "m_NameIndex")) == "$Globals"
                    && Items(group, "m_VectorParams").Any(field => Name(Number(field, "m_NameIndex")) == name)).ToArray();
                if (candidates.Length == 0) continue;
                if (candidates.Length != 1) throw new NotSupportedException("Current capture vector bank is ambiguous.");
                var group = candidates[0];
                var sourceGroups = Items(original, "m_ConstantBuffers").Where(value => Name(Number(value, "m_NameIndex")) == "$Globals").ToArray();
                var sourceBindings = Items(original, "m_ConstantBufferBindings").Where(value => Name(Number(value, "m_NameIndex")) == "$Globals").ToArray();
                var addedBindings = Items(added, "m_ConstantBufferBindings").Where(value => Name(Number(value, "m_NameIndex")) == "$Globals").ToArray();
                var sourceTextures = Items(original, "m_TextureParams").Where(value => Name(Number(value, "m_NameIndex")) == capture.TextureName).ToArray();
                var addedTextures = Items(added, "m_TextureParams").Where(value => Name(Number(value, "m_NameIndex")) == capture.TextureName).ToArray();
                if (sourceGroups.Length != 1 || !sourceGroups[0].WriteToByteArray(false).SequenceEqual(group.WriteToByteArray(false))
                    || sourceBindings.Length != 1 || addedBindings.Length != 1
                    || !sourceBindings[0].WriteToByteArray(false).SequenceEqual(addedBindings[0].WriteToByteArray(false))
                    || Number(addedBindings[0], "m_Index") < 0 || Number(addedBindings[0], "m_Index") >= 15
                    || sourceTextures.Length != 1 || addedTextures.Length != 1
                    || !sourceTextures[0].WriteToByteArray(false).SequenceEqual(addedTextures[0].WriteToByteArray(false))
                    || Number(addedTextures[0], "m_Dim") != capture.TextureDimension || Number(addedTextures[0], "m_Index") < 0
                    || Get(addedTextures[0], "m_MultiSampled").AsBool
                    || Number(addedTextures[0], "m_SamplerIndex") < 0
                    || !Get(original, "m_Samplers").WriteToByteArray(false).SequenceEqual(Get(added, "m_Samplers").WriteToByteArray(false)))
                    throw new NotSupportedException("Current capture vector changed its full native bank/register or capture resource/sampler association.");
                var raw = OriginalUnadmittedNativeBuffer.Read(group, Name).Buffer;
                bool found = false;
                for (int index = 0; index < descriptors.Length; index++)
                {
                    var descriptor = descriptors[index];
                    if (descriptor.SourceBufferName != raw.SourceBufferName || descriptor.ByteSize != raw.ByteSize
                        || descriptor.Members.Count != raw.Members.Count || !descriptor.Members.Zip(raw.Members, (member, actual) =>
                            Same(member.Parameter, actual.Parameter)
                            && member.IsMaterialProperty == MaterialProperty(member.Parameter.Semantic, properties)
                            && (member.IsMaterialProperty ? member.RequiredValue == null
                                : member.Parameter.Semantic == name && !string.IsNullOrEmpty(member.RequiredValue))).All(equal => equal)) continue;
                    matched[index] = true; found = true;
                }
                if (!found) throw new NotSupportedException("Current capture vector differs from a complete typed native source-bank descriptor.");
                occurrences++;
            }
            if (occurrences == 0 || matched.Any(value => !value))
                throw new NotSupportedException("Current capture vector descriptors are not fully associated with source stage occurrences.");
        }

        private static bool MaterialProperty(string name, System.Collections.Generic.IReadOnlyDictionary<string, int> properties)
            => properties.ContainsKey(name) || name.EndsWith("_ST", StringComparison.Ordinal)
                && properties.TryGetValue(name.Substring(0, name.Length - 3), out int type) && type == 4;
        private static bool Same(RuntimeBufferParameter first, RuntimeBufferParameter second)
            => first.Semantic == second.Semantic && first.ByteOffset == second.ByteOffset && first.ComponentCount == second.ComponentCount
                && first.MatrixRows == second.MatrixRows && first.ArrayCount == second.ArrayCount && first.NumericType == second.NumericType;
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal static Field ReadRetainedCaptureTexelSizeField(PreviewMonoShaderContract contract)
        {
            if (contract?.Capture == null) return null;
            string name = contract.Capture.TextureName + "_TexelSize";
            var fields = contract.Buffers.SelectMany(bank => bank.Fields.Where(field => field.Name == name).Select(field => new { bank, field })).ToArray();
            if (fields.Length == 0) return null;
            var capture = contract.Capture;
            if (fields.Length != 1 || fields[0].bank.Name != "$Globals" || fields[0].bank.DeferredOriginalInstancing || fields[0].bank.MergedDeclaredExtents
                || fields[0].field.Type != 0 || fields[0].field.Components != 4 || fields[0].field.Rows != 0 || fields[0].field.Count != 1
                || fields[0].field.ArraySize != 0 || fields[0].field.Offset < 0 || fields[0].field.Offset % 16 != 0
                || (long)fields[0].field.Offset + 16 > fields[0].bank.Bytes
                || fields[0].field.UnreadByProgram || fields[0].field.UnconsumedVarying
                || capture.SourceCapturePass != 0 || capture.SourceOrdinaryPass != 1 || capture.DerivativeOrdinaryPass != 0
                || capture.TextureDimension != 2 && capture.TextureDimension != 5
                || !capture.OriginallyUnexposedInputs.Contains(capture.TextureName)
                || !capture.StoredUnexposedInputs.Contains(capture.TextureName) || !capture.StoredUnexposedInputs.Contains(name)
                || !capture.OriginallyUnexposedTextureDimensions.TryGetValue(capture.TextureName, out int dimension) || dimension != capture.TextureDimension
                || contract.Textures.Count(texture => texture.Name == capture.TextureName && texture.Dimension == dimension) != 1
                || !contract.Report.RuntimeRequirements.Any(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex == capture.SourceOrdinaryPass
                    && requirement.BindingName == "$Globals" && requirement.NativeBuffer?.SourceBufferName == "$Globals"
                    && requirement.NativeBuffer.ByteSize == fields[0].bank.Bytes && requirement.NativeBuffer.Members.Any(member => !member.IsMaterialProperty
                        && member.Parameter.Semantic == name && member.Parameter.ByteOffset == fields[0].field.Offset
                        && member.Parameter.ComponentCount == 4 && member.Parameter.MatrixRows == 0 && member.Parameter.ArrayCount == 0
                        && member.Parameter.NumericType == UnityShaderNumericType.Float32 && !string.IsNullOrEmpty(member.RequiredValue))))
                throw new NotSupportedException("Current capture texel size needs its exact consumed Float32x4 native field, capture binding and stored-input absence proof.");
            return fields[0].field;
        }
    }
}
