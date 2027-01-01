using System;
using System.Collections.Generic;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class DirectionalLightingPlan
        {
            private bool directionalReflections;
            private uint offscreenLayers, reflectionLayers, unservedLayers;
            internal uint ReflectionLightingLayers { get; private set; }
            internal bool RequiresOffscreenLighting { get; private set; }

            // A shader selector is shared by every renderer using that shader. Do not
            // change its mono inputs if a different sink could draw it without a bank.
            private void ReadOffscreenLayers(AssetsManager manager, AssetsFileInstance assets,
                StereoRenderingInputs inputs, CancellationToken token)
            {
                foreach (var info in assets.file.GetAssetsOfType(AssetClassID.Camera))
                {
                    token.ThrowIfCancellationRequested();
                    var camera = manager.GetBaseField(assets, info);
                    uint layers = Field(Field(camera, "m_CullingMask"), "m_Bits").AsUInt;
                    if ((inputs & StereoRenderingInputs.OffscreenLighting) != 0 && SingleSliceCameraTarget(CameraTarget(manager, assets, camera)))
                        offscreenLayers |= layers;
                    else unservedLayers |= layers;
                }
                bool reflections = (inputs & StereoRenderingInputs.ReflectionLighting) != 0;
                if (offscreenLayers == 0 && !reflections) return;
                foreach (var info in assets.file.GetAssetsOfType(AssetClassID.ReflectionProbe))
                {
                    token.ThrowIfCancellationRequested();
                    var probe = manager.GetBaseField(assets, info);
                    uint layers = Field(Field(probe, "m_CullingMask"), "m_Bits").AsUInt;
                    // Only a realtime cubemap is drawn by the host's reflection cameras.
                    if (reflections && !probe["m_Type"].IsDummy && !probe["m_Mode"].IsDummy &&
                        Number(probe, "m_Type") == 0 && Number(probe, "m_Mode") == 1)
                        reflectionLayers |= layers;
                    else unservedLayers |= layers;
                }
                offscreenLayers &= ~unservedLayers;
                reflectionLayers &= ~unservedLayers;
            }

            internal bool NeedsMeshLayers => reflectionLayers != 0 || (offscreenLayers != 0 && offscreenLayers != uint.MaxValue);

            internal static uint MeshLayer(AssetsManager manager, AssetsFileInstance assets, AssetTypeValueField renderer)
            {
                var owner = renderer["m_GameObject"];
                if (owner.IsDummy || Number(owner, "m_FileID") != 0) return 0;
                long id = Number(owner, "m_PathID");
                if (id == 0) return 0;
                var gameObject = assets.file.GetAssetInfo(id);
                if (gameObject == null || gameObject.GetTypeId(assets.file) != (int)AssetClassID.GameObject) return 0;
                long layer = Number(manager.GetBaseField(assets, gameObject), "m_Layer");
                return layer is >= 0 and < 32 ? 1u << (int)layer : 0;
            }

            private const string PerDraw = "UnityPerDraw";
            private const int DrawLightBytes = 224, IndexedLightBytes = 1280;
            private static readonly string[] IndexedNames =
                { "unity_LightData", "unity_LightIndices", PerDraw, "BSLOP_LocalPositions", "BSLOP_LocalColors" };

            private static bool IsIndexedInput(string field)
            {
                foreach (string name in IndexedNames)
                    if (name == field) return true;
                return false;
            }

            private static bool SupportsIndexedSelectors(Candidate candidate, Func<long, string> name)
            {
                if (candidate.Instanced || candidate.HasAuthoredInstancing) return false;
                if (candidate.AuthoredSelectors != null) return true;
                // Empty material keywords with ForwardAdd can bypass the normal pass
                // inventory. An unvisited tuple would still select its old fragment.
                if (candidate.ColorSelectors != null && !candidate.ColorSelectors.Contains("INSTANCING_ON")) return true;
                return Plain("progVertex") && Plain("progFragment");

                bool Plain(string stage)
                {
                    foreach (var record in Items(Field(candidate.Pass, stage), "m_SubPrograms"))
                    {
                        if (Items(record, "m_LocalKeywordIndices").Count != 0) return false;
                        foreach (var keyword in Items(record, "m_GlobalKeywordIndices"))
                        {
                            string value = name(Number(keyword));
                            if (value == "INSTANCING_ON" || !IsSupportedEngineColorSelector(value)) return false;
                        }
                    }
                    return true;
                }
            }

            private static bool TryAddLightNames(Dictionary<long, string> names, int last, out int draw)
            {
                draw = -1;
                if (last > int.MaxValue - IndexedNames.Length) return false;
                foreach (var pair in names)
                {
                    if (pair.Value == PerDraw)
                    {
                        if (draw >= 0 || pair.Key < 0 || pair.Key > int.MaxValue) return false;
                        draw = (int)pair.Key;
                    }
                    else if (IsIndexedInput(pair.Value)) return false;
                }
                for (int i = 0; i < IndexedNames.Length; ++i)
                {
                    int id = last + 1 + i;
                    if (IndexedNames[i] == PerDraw)
                    {
                        if (draw >= 0) continue;
                        draw = id;
                    }
                    names.Add(id, IndexedNames[i]);
                }
                return true;
            }

            // The caller owns an uncommitted copy. Encode both binding groups against
            // the original metadata before publishing the fields to that copy.
            private static void BindPerObjectLights(UnityProgram program, AssetTypeValueField record,
                Func<long, string> name, int last, int drawId, bool vertex = false)
            {
                var groups = Array(Field(record, "m_ConstantBuffers"));
                var bindings = Array(Field(record, "m_ConstantBufferBindings"));
                AssetTypeValueField light = null, draw = null, lightBinding = null;
                int drawSlot = -1, lightSlot = -1, used = 0;
                string Semantic(AssetTypeValueField field) => name(Number(field, "m_NameIndex"));
                foreach (var group in groups.Children)
                {
                    string id = Semantic(group);
                    if (id == BufferName) light = group;
                    if (id == PerDraw) draw = group;
                }
                foreach (var binding in bindings.Children)
                {
                    int slot = checked((int)Number(binding, "m_Index"));
                    Require(slot >= 0 && slot < D3D11CurrentUrpForwardAdapter.BindableConstantBufferCount &&
                        (used & 1 << slot) == 0, "Invalid or aliased lighting buffer slot");
                    used |= 1 << slot;
                    string id = Semantic(binding);
                    if (id == BufferName) { lightBinding = binding; lightSlot = slot; }
                    if (id == PerDraw) drawSlot = slot;
                }
                bool fresh = draw == null;
                Require(light != null && lightSlot >= 0 && Number(light, "m_Size") == BufferBytes &&
                    fresh == (drawSlot < 0), "Missing or incomplete per-object lighting binding");

                // URP 17.3 UnityInput.hlsl, UnityPerDraw: float4 unity_LightData,
                // then float4 unity_LightIndices[2]. Preserve any preceding draw fields.
                if (fresh)
                {
                    drawSlot = 0;
                    while ((used & 1 << drawSlot) != 0) ++drawSlot;
                    Require(drawSlot < D3D11CurrentUrpForwardAdapter.BindableConstantBufferCount, "No free per-draw slot");
                    draw = light.Clone();
                    SetNumber(Field(draw, "m_NameIndex"), drawId);
                    ReplaceArray(Array(Field(draw, "m_MatrixParams")), new List<AssetTypeValueField>());
                }
                else
                {
                    // All admitted UnityPerDraw rows stay at their original offsets.
                    LegacyNativePerDrawProfiles.Create(draw, name);
                }
                var lightFields = new List<AssetTypeValueField>(Items(light, "m_VectorParams"));
                var drawFields = fresh ? new List<AssetTypeValueField>(2) : new List<AssetTypeValueField>(Items(draw, "m_VectorParams"));
                var template = Array(Field(light, "m_VectorParams")).TemplateField;
                drawFields.Add(Vector(last + 1, 176, 0));
                drawFields.Add(Vector(last + 2, 192, 2));
                lightFields.Add(Vector(last + 4, BufferBytes, 16));
                lightFields.Add(Vector(last + 5, BufferBytes + 16 * RowBytes, 16));
                var lightEdit = Encode(light, lightFields, BufferName, IndexedLightBytes);
                var drawEdit = Encode(draw, drawFields, PerDraw, DrawLightBytes);
                program.Dxbc = D3D11CurrentUrpForwardAdapter.GatherPerObjectLights(program.Dxbc, lightSlot, drawSlot, fresh, vertex);
                program.Bindings = fresh
                    ? UnityBindings.AddConstantBuffer(program, record, name, new[] { lightEdit },
                        PerDraw, DrawLightBytes, drawSlot, drawEdit.ReplacementGroup)
                    : UnityBindings.Rewrite(program, record, name, new[] { lightEdit, drawEdit }, null);

                SetNumber(Field(light, "m_Size"), IndexedLightBytes);
                SetNumber(Field(draw, "m_Size"), DrawLightBytes);
                ReplaceArray(Array(Field(light, "m_VectorParams")), lightFields);
                ReplaceArray(Array(Field(draw, "m_VectorParams")), drawFields);
                if (fresh)
                {
                    var binding = lightBinding.Clone();
                    SetNumber(Field(binding, "m_NameIndex"), drawId);
                    SetNumber(Field(binding, "m_Index"), drawSlot);
                    ReplaceArray(groups, new List<AssetTypeValueField>(groups.Children) { draw });
                    ReplaceArray(bindings, new List<AssetTypeValueField>(bindings.Children) { binding });
                }
                UnityBindings.Validate(program, record, name);

                AssetTypeValueField Vector(int id, int offset, int count)
                {
                    var field = ValueBuilder.DefaultValueFieldFromArrayTemplate(template);
                    SetNumber(Field(field, "m_NameIndex"), id);
                    SetNumber(Field(field, "m_Index"), offset);
                    SetNumber(Field(field, "m_Type"), (int)UnityShaderNumericType.Float32);
                    SetNumber(Field(field, "m_ArraySize"), count);
                    SetNumber(Field(field, "m_Dim"), 4);
                    return field;
                }

                BufferBindingEdit Encode(AssetTypeValueField group, List<AssetTypeValueField> vectors, string id, int size)
                    => new BufferBindingEdit
                    {
                        SourceName = id, TargetName = id, TargetSize = size,
                        ReplacementGroup = NativeCameraGlobals.EncodeGroup(vectors, Items(group, "m_MatrixParams"),
                            size / RowBytes, program.Version, Semantic, id)
                    };
            }
        }
    }
}
