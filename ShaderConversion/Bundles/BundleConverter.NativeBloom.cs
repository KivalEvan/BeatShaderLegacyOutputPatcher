using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;
using static ShaderConversion.CurrentUrpForwardAdapterProof;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class DirectionalLightingPlan
        {
            private static bool UsesBloom(Candidate item)
            {
                for (; item != null; item = item.Next)
                    if (item.NativeBloom || item.NativeFog) return true;
                return false;
            }

            private static bool IsNativeBloomScalar(RuntimeBufferParameter field, int stage)
            {
                if (!IsBloomFogField(field.Semantic)) return false;
                bool coordinate = field.Semantic == BloomRatioName || field.Semantic == BloomEyeName;
                Require((stage == 1) == coordinate && field.NumericType == UnityShaderNumericType.Float32 &&
                    field.ComponentCount == (field.Semantic == BloomRatioName ? 2 : 1) &&
                    field.MatrixRows == 0 && field.ArrayCount == 0, "Unexpected native bloom input type or stage");
                return true;
            }

            private static int PrepareBloomName(Candidate item, Dictionary<long, string> indices,
                Dictionary<string, AssetTypeValueField> properties)
            {
                Require(!item.Instanced && !properties.Keys.Any(StereoBlitResult.IsBloomFogInput) &&
                    !ShaderSerializationSchema.NonModifiableTextures(item.Shader).Any(p => StereoBlitResult.IsBloomFogInput(Text(p, "first"))) &&
                    !indices.ContainsValue(NativeEyeOffsets), "Ambiguous native bloom ownership");
                return RegisterPassName(item, indices, NativeEyeOffsets);
            }

            private static int RegisterPassName(Candidate item, Dictionary<long, string> indices, string name)
                => RegisterPassName(item.Pass, indices, name);

            private static int RegisterPassName(AssetTypeValueField pass, Dictionary<long, string> indices, string name)
            {
                Require(!indices.ContainsValue(name), "A private pass binding already exists");
                long last = indices.Keys.Max();
                RequireLimit(last < int.MaxValue, "Pass name index exceeds range");
                int index = (int)last + 1;
                indices.Add(index, name);
                var entries = Array(Field(pass, "m_NameIndices"));
                bool sorted = entries.Children.Select(pair => Text(pair, "first")).SequenceEqual(
                    entries.Children.Select(pair => Text(pair, "first")).OrderBy(n => n, StringComparer.Ordinal));
                AppendPair(entries, name, index);
                if (sorted) entries.Children.Sort((a, b) => string.CompareOrdinal(Text(a, "first"), Text(b, "first")));
                return index;
            }

            // The game's camera provides the texture, ratio and fog scalars by their
            // original names. Only the scalar eye offset changed shape. A vacant
            // row in both stages keeps the other offsets and bank size unchanged.
            private static void PrepareBloomPair(AssetTypeValueField vertex, UnityProgram vs,
                AssetTypeValueField fragment, UnityProgram ps, Func<long, string> name, int targetName)
            {
                var v = OriginalSpiSourceLayout.Read(vertex, name, 1, true);
                var p = OriginalSpiSourceLayout.Read(fragment, name, 0, true);
                PrepareBloomPair(vertex, vs, ps, name, targetName, v, p);
            }

            private static void PrepareBloomPair(AssetTypeValueField vertex, UnityProgram vs, UnityProgram ps,
                Func<long, string> name, int targetName, OriginalSpiSourceLayout v, OriginalSpiSourceLayout p,
                bool signedPhysicalEye = false)
            {
                OriginalSpsSourceBuffer Bank(OriginalSpiSourceLayout stage, string key)
                {
                    var match = stage.Buffers.SingleOrDefault(b => b.Layout.SourceBufferName == key);
                    Require(match != null, "Missing native bloom input bank " + key);
                    return match;
                }
                var globals = Bank(v, "$Globals");
                var material = Bank(p, "$Globals");
                var camera = Bank(v, "UnityPerCamera");
                var ratio = BloomField(globals.Layout, BloomRatioName, 2);
                var eye = BloomField(globals.Layout, BloomEyeName, 1);
                var sign = BloomField(camera.Layout, "_ProjectionParams", 4);
                var x = Word(globals.Register, ratio);
                var y = Word(globals.Register, ratio, 1);
                var offset = Word(globals.Register, eye);
                var projection = Word(camera.Register, sign);
                var texture = p.Textures.SingleOrDefault(t => t.BindingName == BloomTextureName);
                Require(texture != null && texture.UnityDimension == 2 && texture.SamplerRegister >= 0,
                    "Native bloom requires a sampled single-slice Texture2D");
                var proof = D3D11ProgramRetargeter.ValidateNativeBloomPair(vs.Dxbc, v.Plan, ps.Dxbc, p.Plan,
                    x, y, offset, projection, texture.Register, texture.SamplerRegister, signedPhysicalEye);
                RequireProgram(proof.RejectionKind, "Native bloom pair: " + string.Join("; ", proof.Diagnostics));

                int size = globals.Layout.ByteSize;
                int target = size / 16 - 1;
                Require(size == material.Layout.ByteSize && size % 16 == 0 && target >= 0 &&
                    v.Plan.Buffers.Single(b => b.Register == globals.Register).ReadableMasks[target] == 0 &&
                    p.Plan.Buffers.Single(b => b.Register == material.Register).ReadableMasks[target] == 0,
                    "No trailing shared row for native per-eye offsets");
                vs.Dxbc = D3D11CurrentUrpForwardAdapter.UseNativeBloomOffsets(vs.Dxbc, x, y, offset, projection, target);

                var edit = new BufferBindingEdit { SourceName = "$Globals", TargetName = "$Globals", TargetSize = size,
                    AppendedVector = new RuntimeBufferParameter(NativeEyeOffsets, target * 16, 4) };
                edit.ParameterOffsets.Add(BloomEyeName, null);
                vs.Bindings = UnityBindings.Rewrite(vs, vertex, name, new[] { edit }, null);
                var bank = Items(vertex, "m_ConstantBuffers").Single(b => name(Number(b, "m_NameIndex")) == "$Globals");
                var fields = Items(bank, "m_VectorParams");
                var vector = fields.Single(f => name(Number(f, "m_NameIndex")) == BloomEyeName);
                fields.Remove(vector);
                SetNumber(Field(vector, "m_Index"), target * 16);
                SetNumber(Field(vector, "m_NameIndex"), targetName);
                SetNumber(Field(vector, "m_Dim"), 4);
                fields.Add(vector);
                UnityBindings.Validate(vs, vertex, name);
            }
        }
    }
}
