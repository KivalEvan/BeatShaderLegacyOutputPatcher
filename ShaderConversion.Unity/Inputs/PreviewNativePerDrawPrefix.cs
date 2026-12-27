using System;

namespace ShaderConversion.Unity
{
    // Serialized layout matching only; renderer admission and actual program reads are separate contracts.
    internal static class PreviewNativePerDrawPrefix
    {
        [Flags]
        internal enum Fields { None = 0, ObjectToWorld = 1, WorldToObject = 2, WorldTransformParams = 4 }

        internal static bool Matches(PreviewMonoShaderContract.Buffer draw, int bytes, Fields required, Fields optional = Fields.None)
        {
            if (draw == null || draw.Name != "UnityPerDraw" || (bytes != 160 && bytes != 176) || draw.Bytes != bytes
                || (required & Fields.ObjectToWorld) == 0) return false;
            var found = Fields.None;
            foreach (var field in draw.Fields)
            {
                Fields identity;
                int offset, rows;
                switch (field.Name)
                {
                    case "unity_ObjectToWorld": identity = Fields.ObjectToWorld; offset = 0; rows = 4; break;
                    case "unity_WorldToObject": identity = Fields.WorldToObject; offset = 64; rows = 4; break;
                    case "unity_WorldTransformParams": identity = Fields.WorldTransformParams; offset = 144; rows = 0; break;
                    default: return false;
                }
                if ((found & identity) != 0 || ((required | optional) & identity) == 0 || field.Offset != offset
                    || field.Type != 0 || field.Components != 4 || field.Rows != rows || field.Count != 1 || field.ArraySize != 0) return false;
                found |= identity;
            }
            return (found & required) == required;
        }
    }
}
