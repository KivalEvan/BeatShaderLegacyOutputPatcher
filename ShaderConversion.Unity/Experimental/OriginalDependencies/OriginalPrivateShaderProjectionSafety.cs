using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    // Final physical Shader check shared by private append plans. Getter manifests
    // alone cannot prove that another retained Shader has no native GrabPass.
    internal static class OriginalPrivateShaderProjectionSafety
    {
        internal static void RequireNoNativeGrabPass(byte[] bytes, string scope)
        {
            var file = new AssetsFile();
            try
            {
                file.Read(new MemoryStream(bytes, false));
                foreach (var info in file.GetAssetsOfType(AssetClassID.Shader))
                {
                    OriginalContentArchive.Require(file.Metadata.TypeTreeEnabled, "Cannot establish final native GrabPass absence without embedded Shader type trees.");
                    var template = new AssetTypeTemplateField(); template.FromTypeTree(file.Metadata.TypeTreeTypes[info.TypeIdOrIndex]);
                    var tree = template.MakeValue(file.Reader, file.Header.DataOffset + info.ByteOffset);
                    OriginalContentArchive.Require(ShaderSerializationSchema.TryRead(tree, out _), "Final " + scope + " Shader schema is unknown.");
                    foreach (var pass in PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(tree, "m_ParsedForm"), "m_SubShaders")
                        .SelectMany(subshader => PreviewMonoShaderContract.Items(subshader, "m_Passes")))
                    {
                        var type = PreviewMonoShaderContract.Get(pass, "m_Type");
                        OriginalContentArchive.Require(type.Value != null && type.Value.ValueType == AssetValueType.Int32 && type.AsInt != 2,
                            "Final " + scope + " plan contains a native GrabPass or an invalid pass type.");
                    }
                }
            }
            finally { file.Reader?.Dispose(); }
        }
    }
}
