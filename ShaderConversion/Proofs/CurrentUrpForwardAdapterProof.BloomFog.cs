using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public sealed partial class CurrentUrpForwardAdapterProof
    {
        internal const string BloomTextureName = "_BloomPrePassTexture";
        internal const string BloomRatioName = "_CustomFogTextureToScreenRatio";
        internal const string NativeEyeOffsets = "_StereoCameraEyeOffsets";
        internal const string BloomEyeName = "_StereoCameraEyeOffset";
        internal const string BloomCoordinatesName = "_SC_CurrentUrpBloomCoordinates";
        internal const string BloomFogFieldName = "_SC_CurrentUrpBloomFog";
        internal const string BloomOrthoFieldName = "_SC_CurrentUrpOrthoParams";
        internal const int BloomCameraBytes = 32;
        internal const int BloomCameraWithOrthoBytes = 48;
        internal const int BloomLightingBytes = 784;
        internal const string OrthoParamsName = "unity_OrthoParams";
        internal static readonly string[] BloomFogValueNames = {
            "_CustomFogOffset", "_CustomFogAttenuation", "_CustomFogHeightFogStartY", "_CustomFogHeightFogHeight"
        };
        internal bool UsesCurrentBloomFog { get; private set; }
        internal bool UsesCurrentBloomOrtho { get; private set; }

        private static bool HasBloomFogDemand(OriginalSpiSourceData source)
            => source.Textures.Any(texture => texture.BindingName == BloomTextureName)
            || source.Buffers.SelectMany(buffer => buffer.Layout.Members).Any(member => IsBloomFogField(member.Parameter.Semantic));

        internal static bool IsBloomFogField(string name)
            => name == BloomRatioName || name == BloomEyeName || BloomFogValueNames.Contains(name);

        internal static RuntimeBufferParameter BloomField(RuntimeNativeBufferPlan bank, string name, int components)
        {
            var matches = bank.Members.Where(member => member.Parameter.Semantic == name).ToArray();
            Require(matches.Length == 1 && !matches[0].IsMaterialProperty && PlainVector(matches[0].Parameter, components)
                && matches[0].Parameter.ByteOffset % 4 == 0 && matches[0].Parameter.ByteOffset % 16 + 4 * components <= 16,
                "Current bloom lacks an exact unexposed Float32 field: " + name);
            return matches[0].Parameter;
        }

        internal static BufferScalarLocation Word(int slot, RuntimeBufferParameter field, int lane = 0)
            => new BufferScalarLocation(slot, (field.ByteOffset + lane * 4) / 16, (field.ByteOffset / 4 + lane) % 4);

        private static void VerifyCurrentBloomFog(OriginalSpiSourceData vertex, OriginalSpiSourceData[] fragments, byte[][] programs)
        {
            var globals = vertex.Buffers.Single(buffer => buffer.Layout.SourceBufferName == "$Globals");
            var camera = vertex.Buffers.Single(buffer => buffer.Layout.SourceBufferName == "UnityPerCamera");
            var projection = BloomField(camera.Layout, "_ProjectionParams", 4);
            Require(camera.Layout.ByteSize == 128 && camera.Layout.Members.Count == 1 && projection.ByteOffset == 64,
                "Current bloom requires the native projection-only Camera128 declaration");
            var ratio = BloomField(globals.Layout, BloomRatioName, 2);
            var eye = BloomField(globals.Layout, BloomEyeName, 1);
            byte[] Code(OriginalSpiSourceData source) => UnityProgram.Parse(programs[source.OriginalProgramIndex]).Dxbc;
            var fragmentCode = fragments.Select(Code).ToArray();
            var proof = D3D11ProgramRetargeter.ValidateInstancedBloomFogCoordinates(Code(vertex), vertex.Plan, fragmentCode,
                fragments.Select(source => source.Plan).ToArray(), Word(globals.Register, ratio), Word(globals.Register, ratio, 1),
                Word(globals.Register, eye), Word(camera.Register, projection), out string semantic, out int index);
            Require(proof.Success, "Current forward normalized bloom coordinates: " + string.Join("; ", proof.Diagnostics));
            for (int i = 0; i < fragments.Length; i++)
            {
                var fragment = fragments[i];
                var resources = fragment.Textures.Where(texture => texture.BindingName == BloomTextureName).ToArray();
                Require(resources.Length == 1 && resources[0].UnityDimension == 2,
                    "Current bloom requires the linked single-sampled Texture2D producer");
                proof = D3D11ProgramRetargeter.ValidateLegacyBloomFogSample(fragmentCode[i], fragment.Plan, semantic, index,
                    resources[0].Register, resources[0].SamplerRegister);
                Require(proof.Success, "Current forward bloom sample: " + string.Join("; ", proof.Diagnostics));
            }
        }

        private static void RelocateCurrentBloomFog(UnityProgram program, AssetTypeValueField record,
            Func<long, string> name, Func<string, long> index, OriginalSpiPipelineSourceLayout layout, bool orthoCameraBank)
        {
            bool vertex = layout.Plan.Stage == 1;
            var globals = NativeBuffer(layout, "$Globals");
            var target = NativeBuffer(layout, vertex ? "UnityPerCamera" : "UnityLighting");
            int targetBytes = vertex ? orthoCameraBank ? BloomCameraWithOrthoBytes : BloomCameraBytes : BloomLightingBytes;
            int targetRow = vertex ? 1 : targetBytes / 16 - 1;
            string[] fields = vertex ? new[] { BloomRatioName, BloomEyeName } : BloomFogValueNames;
            string vectorName = vertex ? BloomCoordinatesName : BloomFogFieldName;
            var mapping = new Dictionary<BufferScalarLocation, BufferScalarLocation>();
            var materialEdit = new BufferBindingEdit { SourceName = "$Globals", TargetName = "$Globals", TargetSize = globals.Layout.ByteSize };
            int lane = 0;
            foreach (string fieldName in fields)
            {
                int components = fieldName == BloomRatioName ? 2 : 1;
                var field = BloomField(globals.Layout, fieldName, components);
                for (int i = 0; i < components; i++)
                    mapping.Add(Word(globals.Register, field, i), new BufferScalarLocation(target.Register, targetRow, lane++));
                materialEdit.ParameterOffsets.Add(fieldName, null);
            }
            var targetEdit = new BufferBindingEdit {
                SourceName = target.Layout.SourceBufferName,
                TargetName = vertex ? CameraBufferName : "UnityLighting",
                TargetSize = targetBytes,
                AppendedVector = new RuntimeBufferParameter(vectorName, targetRow * 16, 4)
            };
            if (vertex)
            {
                var projection = BloomField(target.Layout, "_ProjectionParams", 4);
                mapping.Add(Word(target.Register, projection), new BufferScalarLocation(target.Register, 0, 0));
                targetEdit.ParameterOffsets.Add("_ProjectionParams", 0);
                targetEdit.ParameterNames.Add("_ProjectionParams", CameraFieldName);
            }
            program.Dxbc = D3D11CurrentUrpForwardAdapter.RelocateBloomFog(program.Dxbc, layout.Plan,
                mapping, target.Register, targetBytes / 16, replaceTargetBank: vertex);
            program.Bindings = UnityBindings.Rewrite(program, record, name, new[] { materialEdit, targetEdit }, null);

            var material = Items(record, "m_ConstantBuffers").Single(group => name(Number(group, "m_NameIndex")) == "$Globals");
            ReplaceArray(Array(Field(material, "m_VectorParams")), Items(material, "m_VectorParams")
                .Where(field => !materialEdit.ParameterOffsets.ContainsKey(name(Number(field, "m_NameIndex")))).ToList());
            var bank = Items(record, "m_ConstantBuffers").Single(group => name(Number(group, "m_NameIndex")) == targetEdit.SourceName);
            var vectors = Items(bank, "m_VectorParams").ToList();
            if (vertex)
            {
                var binding = Items(record, "m_ConstantBufferBindings").Single(value => Number(value, "m_NameIndex") == Number(bank, "m_NameIndex"));
                SetNumber(Field(bank, "m_NameIndex"), index(CameraBufferName));
                SetNumber(Field(binding, "m_NameIndex"), index(CameraBufferName));
                var projection = vectors.Single();
                SetNumber(Field(projection, "m_NameIndex"), index(CameraFieldName));
                SetNumber(Field(projection, "m_Index"), 0);
            }
            var appended = vectors.First().Clone();
            SetNumber(Field(appended, "m_NameIndex"), index(vectorName));
            SetNumber(Field(appended, "m_Index"), targetRow * 16);
            SetNumber(Field(appended, "m_Dim"), 4);
            ReplaceArray(Array(Field(bank, "m_VectorParams")), vectors.Append(appended).ToList());
            SetNumber(Field(bank, "m_Size"), targetBytes);
            if (!vertex && layout.Buffers.Any(buffer => buffer.Layout.SourceBufferName == "UnityPerCamera"))
                RelocateBloomOrthoFlag(program, record, name, index, layout);
            UnityBindings.Validate(program, record, name);
        }

        private static bool IsBloomOrthoBank(RuntimeNativeBufferPlan bank,
            Dictionary<string, AssetTypeValueField> properties)
            => bank.ByteSize == 128 && bank.Members.Count == 1 && !properties.ContainsKey(OrthoParamsName)
                && bank.Members[0].Parameter.Semantic == OrthoParamsName && bank.Members[0].Parameter.ByteOffset == 112
                && PlainVector(bank.Members[0].Parameter, 4);

        private static void RelocateBloomOrthoFlag(UnityProgram program, AssetTypeValueField record,
            Func<long, string> name, Func<string, long> index, OriginalSpiPipelineSourceLayout layout)
        {
            var camera = NativeBuffer(layout, "UnityPerCamera");
            const int row = BloomCameraWithOrthoBytes / 16 - 1;
            var field = camera.Layout.Members.Single(member => member.Parameter.Semantic == OrthoParamsName).Parameter;
            var mapping = new Dictionary<BufferScalarLocation, BufferScalarLocation>
            {
                { Word(camera.Register, field, 3), new BufferScalarLocation(camera.Register, row, 3) }
            };
            // Replacing the source declaration also proves this stage reads only the orthographic flag.
            program.Dxbc = D3D11CurrentUrpForwardAdapter.RelocateBloomFog(program.Dxbc, layout.Plan,
                mapping, camera.Register, BloomCameraWithOrthoBytes / 16, replaceTargetBank: true);
            var edit = new BufferBindingEdit {
                SourceName = "UnityPerCamera", TargetName = CameraBufferName, TargetSize = BloomCameraWithOrthoBytes
            };
            // Retargeted MONO stages can retain the original camera-position declaration.
            // Replacing the complete slot above proves it has no remaining executable reads.
            foreach (var member in camera.Layout.Members)
                if (member.Parameter.Semantic != OrthoParamsName)
                    edit.ParameterOffsets.Add(member.Parameter.Semantic, null);
            edit.ParameterNames.Add(OrthoParamsName, BloomOrthoFieldName);
            edit.ParameterOffsets.Add(OrthoParamsName, row * 16);
            program.Bindings = UnityBindings.Rewrite(program, record, name, new[] { edit }, null);
            var bank = Items(record, "m_ConstantBuffers").Single(group => name(Number(group, "m_NameIndex")) == edit.SourceName);
            var binding = Items(record, "m_ConstantBufferBindings").Single(value => Number(value, "m_NameIndex") == Number(bank, "m_NameIndex"));
            SetNumber(Field(bank, "m_NameIndex"), index(CameraBufferName));
            SetNumber(Field(binding, "m_NameIndex"), index(CameraBufferName));
            SetNumber(Field(bank, "m_Size"), edit.TargetSize);
            var vector = Items(bank, "m_VectorParams").Single(item => name(Number(item, "m_NameIndex")) == OrthoParamsName);
            ReplaceArray(Array(Field(bank, "m_VectorParams")), new List<AssetTypeValueField> { vector });
            SetNumber(Field(vector, "m_NameIndex"), index(BloomOrthoFieldName));
            SetNumber(Field(vector, "m_Index"), row * 16);
        }
    }
}
