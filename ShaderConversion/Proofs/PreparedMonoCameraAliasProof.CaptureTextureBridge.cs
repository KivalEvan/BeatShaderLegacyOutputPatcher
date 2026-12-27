using System;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal sealed partial class PreparedMonoCameraAliasProof
    {
        private static PreparedMonoCaptureTextureBridge ProjectRetainedMonoCaptureTexture(AssetTypeValueField original,
            AssetTypeValueField execution, AssetTypeValueField target, OriginalSpiCaptureCameraAliasProof head)
        {
            string textureName = head.CaptureTextureName;
            var sourceProperties = Items(Field(Field(original, "m_ParsedForm"), "m_PropInfo"), "m_Props");
            var headProperties = Items(Field(Field(execution, "m_ParsedForm"), "m_PropInfo"), "m_Props");
            var targetArray = Array(Field(Field(Field(target, "m_ParsedForm"), "m_PropInfo"), "m_Props"));
            Require(!sourceProperties.Any(property => Text(property, "m_Name") == textureName)
                && (original["m_NonModifiableTextures"].IsDummy || !Items(original, "m_NonModifiableTextures")
                    .Any(entry => Text(entry, "first") == textureName)),
                "Retained-MONO capture cannot replace an authored or immutable capture texture property");
            Require(headProperties.Count >= sourceProperties.Count && sourceProperties.Select((property, index) =>
                property.WriteToByteArray(false).SequenceEqual(headProperties[index].WriteToByteArray(false))).All(equal => equal),
                "Retained-MONO capture head changed its complete authored property prefix");
            var matches = headProperties.Select((property, index) => new { property, index })
                .Where(row => Text(row.property, "m_Name") == textureName).ToArray();
            Require(matches.Length == 1 && matches[0].index >= sourceProperties.Count,
                "Retained-MONO capture requires one appended head capture texture declaration");
            int ordinal = matches[0].index;
            var expected = ValueBuilder.DefaultValueFieldFromArrayTemplate(targetArray.TemplateField);
            Require(expected.Children.Select(field => field.FieldName).SequenceEqual(new[] { "m_Name", "m_Description", "m_Attributes", "m_Type", "m_Flags",
                    "m_DefValue[0]", "m_DefValue[1]", "m_DefValue[2]", "m_DefValue[3]", "m_DefTexture" })
                && Field(expected, "m_DefTexture").Children.Select(field => field.FieldName).SequenceEqual(new[] { "m_DefaultName", "m_TexDim" }),
                "Retained-MONO capture bridge has another property schema");
            Field(expected, "m_Name").AsString = Field(expected, "m_Description").AsString = textureName;
            SetNumber(Field(expected, "m_Type"), 4); SetNumber(Field(expected, "m_Flags"), 1);
            Field(Field(expected, "m_DefTexture"), "m_DefaultName").AsString = "";
            SetNumber(Field(Field(expected, "m_DefTexture"), "m_TexDim"), head.CaptureTextureDimension);
            RequirePreserved(expected.WriteToByteArray(false).SequenceEqual(matches[0].property.WriteToByteArray(false)),
                "Retained-MONO capture requires the exact canonical authenticated head bridge declaration");
            Require(targetArray.Children.Count == headProperties.Count && targetArray.Children.Select((property, index) =>
                property.WriteToByteArray(false).SequenceEqual(headProperties[index].WriteToByteArray(false))).All(equal => equal),
                "Retained-MONO capture property projection has another preimage");
            string before = Hash(targetArray.Children[ordinal].WriteToByteArray(false));
            SetNumber(Field(Field(targetArray.Children[ordinal], "m_DefTexture"), "m_TexDim"), 2);
            var restored = targetArray.Children[ordinal].Clone();
            SetNumber(Field(Field(restored, "m_DefTexture"), "m_TexDim"), head.CaptureTextureDimension);
            RequirePreserved(restored.WriteToByteArray(false).SequenceEqual(headProperties[ordinal].WriteToByteArray(false))
                && targetArray.Children.Where((property, index) => index != ordinal).Select(property => Hash(property.WriteToByteArray(false)))
                    .SequenceEqual(headProperties.Where((property, index) => index != ordinal).Select(property => Hash(property.WriteToByteArray(false)))),
                "Retained-MONO capture changed another property/default/flag byte");
            return new PreparedMonoCaptureTextureBridge(textureName, ordinal, sourceProperties.Count, head.CaptureTextureDimension,
                before, Hash(targetArray.Children[ordinal].WriteToByteArray(false)));
        }
    }

    internal sealed class PreparedMonoCaptureTextureBridge
    {
        internal readonly string TextureName, HeadPropertySha256, MonoPropertySha256;
        internal readonly int PropertyIndex, OriginalPropertyCount, HeadDimension;
        internal int MonoDimension => 2;
        internal PreparedMonoCaptureTextureBridge(string texture, int index, int originalCount, int headDimension, string before, string after)
        { TextureName = texture; PropertyIndex = index; OriginalPropertyCount = originalCount; HeadDimension = headDimension; HeadPropertySha256 = before; MonoPropertySha256 = after; }
    }
}
