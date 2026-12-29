using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class SceneColorTextureArray
    {
        private const string Stereo = "STEREO_INSTANCING_ON";
        private const int Texture2D = 2, Texture2DArray = 5;

        internal static bool HasLegacySelector(AssetTypeValueField pass, string alias)
        {
            if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6)
                return false;
            var names = Items(pass, "m_NameIndices");
            var bindingNames = names.Where(pair => Text(pair, "first") == alias).ToArray();
            var stereoNames = names.Where(pair => Text(pair, "first") == Stereo).ToArray();
            if (bindingNames.Length != 1 || stereoNames.Length != 1) return false;
            long binding = Number(bindingNames[0], "second"), stereo = Number(stereoNames[0], "second");
            return Items(Field(pass, "progFragment"), "m_SubPrograms").Any(row =>
                Items(row, "m_GlobalKeywordIndices").Any(key => Number(key) == stereo)
                && Items(row, "m_TextureParams").Any(texture => Number(texture, "m_NameIndex") == binding
                    && Number(texture, "m_Dim") == Texture2D));
        }

        internal static void Convert(AssetTypeValueField vertexRow, AssetTypeValueField pixelRow,
            AssetTypeValueField binding, UnityProgram vertex, UnityProgram pixel, Func<long, string> name,
            List<byte[]> programs, bool sharedTexels, bool replacePending)
        {
            Require(vertex.Keywords.SequenceEqual(new[] { Stereo }) && pixel.Keywords.SequenceEqual(new[] { Stereo })
                && vertex.LocalKeywords.Length == 0 && pixel.LocalKeywords.Length == 0,
                "Legacy Texture2D conversion requires exact non-object-instanced SPI selectors");
            int texture = checked((int)Number(binding, "m_Index"));
            int sampler = checked((int)Number(binding, "m_SamplerIndex"));
            var alias = name(Number(binding, "m_NameIndex"));
            var projectionSign = ProjectionSign(vertexRow, name);
            int vsVp = StereoVp(vertexRow, name), psVp = StereoVp(pixelRow, name);
            var gridFields = psVp >= 0 && vsVp >= 0 ? FloatScalars(pixelRow, name) : null;
            try
            {
                pixel.Dxbc = D3D11SpiCaptureArray.Convert(vertex.Dxbc, pixel.Dxbc,
                    texture, sampler, projectionSign, vsVp >= 0 ? psVp : -1, gridFields,
                    sharedTexels ? TexelSize(pixelRow, name, alias + "_TexelSize") : null);
            }
            catch (UnsupportedProgramException error)
            {
                throw new UnsupportedShaderException("Unverified legacy capture coordinates: " + error.Message);
            }
            catch (InvalidOperationException)
            {
                throw new UnsupportedShaderException("Legacy capture declaration or link is ambiguous");
            }
            pixel.Bindings = UnityBindings.Rewrite(pixel, pixelRow, name, null, new HashSet<string>(StringComparer.Ordinal) { alias });
            SetNumber(Field(binding, "m_Dim"), Texture2DArray);
            UnityBindings.Validate(pixel, pixelRow, name);
            if (replacePending)
            {
                programs[checked((int)Number(pixelRow, "m_BlobIndex"))] = pixel.Encode();
                return;
            }
            Require(programs.Count < UnityProgramTable.MaximumOutputProgramCount, "Capture program table is full");
            SetNumber(Field(pixelRow, "m_BlobIndex"), programs.Count);
            programs.Add(pixel.Encode());
        }

        // RequireTexelSize checked the global float4. Bind this exact selector's row, not a sibling's.
        private static (int Register, int Row)? TexelSize(AssetTypeValueField row, Func<long, string> name, string field)
        {
            const string Group = "$Globals";
            var buffer = Buffer(row, name, Group);
            int register = Register(row, name, Group);
            if (buffer == null || register < 0) return null;
            var size = Items(buffer, "m_VectorParams").SingleOrDefault(f => name(Number(f, "m_NameIndex")) == field);
            if (size == null) return null;
            return (register, checked((int)Number(size, "m_Index")) / 16);
        }

        internal static (int Register, int Row)? ProjectionSign(AssetTypeValueField row, Func<long, string> name, bool stereo = true)
        {
            const string Group = "UnityPerCamera";
            var buffer = Buffer(row, name, Group);
            int projectionRow = stereo ? 4 : 5;
            if (buffer == null || Number(buffer, "m_Size") != (stereo ? 128 : 144)) return null;
            var fields = Items(buffer, "m_VectorParams").Where(f => name(Number(f, "m_NameIndex")) == "_ProjectionParams").ToArray();
            if (fields.Length != 1 || Number(fields[0], "m_Type") != 0 || Number(fields[0], "m_ArraySize") != 0
                || Number(fields[0], "m_Index") != projectionRow * 16 || Number(fields[0], "m_Dim") != 4) return null;
            int register = Register(row, name, Group);
            return register < 0 ? ((int Register, int Row)?)null : (register, projectionRow);
        }

        internal static int StereoVp(AssetTypeValueField row, Func<long, string> name)
        {
            const string Group = "UnityStereoGlobals";
            var buffer = Buffer(row, name, Group);
            if (buffer == null || Number(buffer, "m_Size") != 1088) return -1;
            var fields = Items(buffer, "m_MatrixParams").Where(f => name(Number(f, "m_NameIndex")) == "unity_StereoMatrixVP").ToArray();
            if (fields.Length != 1 || Number(fields[0], "m_Type") != 0 || Number(fields[0], "m_ArraySize") != 2
                || Number(fields[0], "m_Index") != 384 || Number(fields[0], "m_RowCount") != 4) return -1;
            return Register(row, name, Group);
        }

        private static IReadOnlyList<(int Register, int Row, int Lane)> FloatScalars(AssetTypeValueField row, Func<long, string> name)
        {
            const string Group = "$Globals";
            var buffer = Buffer(row, name, Group);
            int register = Register(row, name, Group);
            if (buffer == null || register < 0) return null;
            var values = new List<(int Register, int Row, int Lane)>();
            foreach (var field in Items(buffer, "m_VectorParams"))
            {
                if (Number(field, "m_Type") != 0 || Number(field, "m_ArraySize") != 0 || Number(field, "m_Dim") != 1)
                    continue;
                long offset = Number(field, "m_Index");
                if (offset < 0 || offset % 4 != 0 || offset + 4 > Number(buffer, "m_Size") || offset / 16 >= 4096)
                    return null;
                if (values.Count == 64) return null;
                values.Add((register, (int)(offset / 16), (int)(offset % 16 / 4)));
            }
            return values;
        }

        private static AssetTypeValueField Buffer(AssetTypeValueField row, Func<long, string> name, string semantic)
            => Items(row, "m_ConstantBuffers").SingleOrDefault(group => name(Number(group, "m_NameIndex")) == semantic);

        private static int Register(AssetTypeValueField row, Func<long, string> name, string semantic)
        {
            var binding = Items(row, "m_ConstantBufferBindings").SingleOrDefault(slot => name(Number(slot, "m_NameIndex")) == semantic);
            return binding == null ? -1 : checked((int)Number(binding, "m_Index"));
        }
    }
}
