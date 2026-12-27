using System;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal sealed partial class CurrentNamedCaptureCameraProof
    {
        internal static CurrentNamedCaptureCameraProof BindOriginalSpi(OriginalSpiCaptureCameraAliasProof camera,
            AssetTypeValueField original, AssetTypeValueField projected, string version, bool bigEndian, string cameraTag)
        {
            if (camera == null) throw new ArgumentNullException(nameof(camera));
            camera.ValidateSource(original, camera.Report);
            Require(!bigEndian && !string.IsNullOrEmpty(cameraTag), "Original-SPI capture needs its exact private camera tag");
            var alias = camera.CopyPrivateTree();
            var schema = ShaderSerializationSchema.Read(alias);
            var expectedPrograms = ShaderProgramLayout.Read(alias, schema.EntrySize, version, true).TargetPrograms;
            var actualPrograms = ShaderProgramLayout.Read(projected, schema.EntrySize, version, true).TargetPrograms;
            RequirePreserved(expectedPrograms.Count == actualPrograms.Count
                && expectedPrograms.Zip(actualPrograms, (a, b) => a.SequenceEqual(b)).All(equal => equal),
                "Original-SPI capture projection changed its complete camera-alias program table");
            var subs = Items(Field(projected, "m_ParsedForm"), "m_SubShaders");
            Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == camera.DerivativePassCount,
                "Original-SPI capture projection requires its sole authenticated continuation");
            var expected = Items(Items(Field(alias, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[1];
            if (camera.ShadowPassSha256 != null)
            {
                var originalShadow = Items(Items(Field(original, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[2];
                RequirePreserved(originalShadow.WriteToByteArray(false).SequenceEqual(Items(subs[0], "m_Passes")[1].WriteToByteArray(false)),
                    "The capture projection changed the authenticated ShadowCaster.");
            }
            var actual = Items(subs[0], "m_Passes")[0];
            RequirePreserved(expected.Children.Count == actual.Children.Count
                && expected.Children.Where(field => field.FieldName != "m_State").All(field =>
                    field.WriteToByteArray(false).SequenceEqual(Field(actual, field.FieldName).WriteToByteArray(false))),
                "Original-SPI capture projection changed continuation metadata outside its scheduling state");
            var expectedState = Field(expected, "m_State"); var actualState = Field(actual, "m_State");
            RequirePreserved(expectedState.Children.Count == actualState.Children.Count
                && expectedState.Children.Where(field => field.FieldName != "m_Tags").All(field =>
                    field.WriteToByteArray(false).SequenceEqual(Field(actualState, field.FieldName).WriteToByteArray(false))),
                "Original-SPI capture projection changed its original continuation render state");
            var expectedTags = Items(Field(expectedState, "m_Tags"), "tags");
            var actualTags = Items(Field(actualState, "m_Tags"), "tags");
            bool LightMode(AssetTypeValueField tag) => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase);
            Require(expectedTags.Count(LightMode) <= 1 && actualTags.Count(LightMode) == 1
                && Text(actualTags.Single(LightMode), "second") == cameraTag,
                "Original-SPI capture projection lost its exact private scheduling tag");
            RequirePreserved(expectedTags.Where(tag => !LightMode(tag)).Select(tag => Hash(tag.WriteToByteArray(false)))
                .SequenceEqual(actualTags.Where(tag => !LightMode(tag)).Select(tag => Hash(tag.WriteToByteArray(false)))),
                "Original-SPI capture projection changed unrelated continuation tags");
            return new CurrentNamedCaptureCameraProof(camera.Report, camera.SourceShaderSha256,
                Hash(projected.WriteToByteArray(false)), camera.Banks.ToArray(), camera.Occurrences.ToArray(),
                camera.LinkedPairs, false, camera);
        }
    }
}
