using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    internal sealed partial class PreviewMonoBindings
    {
        // Unity Renderer lightmap indices use these unsigned 16-bit sentinel values.
        // https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Renderer-lightmapIndex.html
        private const int UnassignedLightmapIndexUnsigned = 65535;

        private static bool Finite(Vector4 value) => !float.IsNaN(value.x) && !float.IsInfinity(value.x)
            && !float.IsNaN(value.y) && !float.IsInfinity(value.y) && !float.IsNaN(value.z) && !float.IsInfinity(value.z)
            && !float.IsNaN(value.w) && !float.IsInfinity(value.w);

        private static bool SameBakingOutput(LightBakingOutput current, LightBakingOutput recorded)
            => current.probeOcclusionLightIndex == recorded.probeOcclusionLightIndex
                && current.occlusionMaskChannel == recorded.occlusionMaskChannel
                && current.lightmapBakeType == recorded.lightmapBakeType
                && current.mixedLightingMode == recorded.mixedLightingMode
                && current.isBaked == recorded.isBaked;

        private struct DirectionalLightSnapshot
        {
            internal Light Owner;
            internal int Index, CullingMask;
            internal int RenderingLayers;
            internal Matrix4x4 OwnerTransform, VisibleTransform;
            internal Color OwnerColor, FinalColor;
            internal float Intensity, Temperature;
            internal bool UseTemperature;
            internal LightBakingOutput Baking;
            internal Vector4 Color, Position;
            internal void Validate(UniversalLightData data)
            {
                if (!Owner || !Owner.isActiveAndEnabled || Owner.type != LightType.Directional || Owner.cookie
                    || Owner.shadows != LightShadows.None || Owner.bakingOutput.lightmapBakeType != LightmapBakeType.Realtime
                    || Owner.cullingMask != CullingMask || Owner.renderingLayerMask != RenderingLayers
                    || !Owner.transform.localToWorldMatrix.Equals(OwnerTransform) || !Owner.color.Equals(OwnerColor)
                    || Owner.intensity != Intensity || Owner.useColorTemperature != UseTemperature || Owner.colorTemperature != Temperature
                    || !SameBakingOutput(Owner.bakingOutput, Baking) || !data.visibleLights.IsCreated || Index < 0 || Index >= data.visibleLights.Length)
                    throw new NotSupportedException("Current additive Light owner, realtime/no-cookie/no-shadow mode, mask or source values changed before submission.");
                var visible = data.visibleLights[Index];
                if (visible.light != Owner || visible.lightType != LightType.Directional
                    || !visible.localToWorldMatrix.Equals(VisibleTransform) || !visible.finalColor.Equals(FinalColor))
                    throw new NotSupportedException("Current additional directional Light no longer matches its exact camera culling record.");
            }
        }
        private sealed class DirectionalBankSlot
        {
            internal readonly List<Buffer> Banks = new List<Buffer>();
            internal readonly MaterialPropertyBlock Properties = new MaterialPropertyBlock();
            internal int UploadFrame = -1, Uploads, Submissions;
        }
        private static readonly string[] AdditionalLightKeywords = { "DIRECTIONAL", "DIRECTIONAL_COOKIE", "POINT", "POINT_COOKIE", "SPOT" };
        private Buffer[] directionalTemplates;
        private MeshRenderer directionalRenderer;
        private int directionalSlot = -1, directionalFrame = -1, directionalUploadFrame = -1;
        private Camera directionalCamera;
        private UniversalLightData directionalLightData;
        private bool directionalSupportsAdditional, directionalPerVertex, directionalLightLayers;
        private int directionalMain, directionalAdditionalCount, directionalMaxPerObject;
        private readonly List<int> directionalIndices = new List<int>(), directionalScratch = new List<int>();
        private readonly List<Material> directionalMaterials = new List<Material>();
        private readonly List<DirectionalLightSnapshot> directionalLights = new List<DirectionalLightSnapshot>();
        private readonly List<DirectionalBankSlot> directionalBanks = new List<DirectionalBankSlot>();
        private int directionalRecordings, directionalUploads, directionalSubmissionValidations, directionalDraws;
        internal bool HasDirectionalAdditive => contract.SourceControlGeometry?.DirectionalAdditive != null;
        internal int DirectionalAdditiveCount => HasDirectionalAdditive ? directionalLights.Count : 0;

        private void InitializeDirectionalAdditive(MeshRenderer renderer, int slot)
        {
            if (!HasDirectionalAdditive) return;
            directionalRenderer = renderer; directionalSlot = slot;
            ValidateDirectionalRenderer(renderer, slot, null);
        }
        private void ValidateDirectionalRenderer(Renderer renderer, int slot, Camera camera)
        {
            if (!HasDirectionalAdditive) return;
            directionalMaterials.Clear();
            if (directionalRenderer) directionalRenderer.GetSharedMaterials(directionalMaterials);
            if (!directionalRenderer || renderer != directionalRenderer || slot != directionalSlot || !source || source.shader != shader
                || !directionalRenderer.enabled || !directionalRenderer.gameObject.activeInHierarchy || source.enableInstancing
                || directionalRenderer.HasPropertyBlock() || slot < 0 || slot >= directionalMaterials.Count
                || directionalMaterials[slot] != source
                || directionalRenderer.lightProbeUsage != LightProbeUsage.Off && directionalRenderer.lightProbeUsage != LightProbeUsage.BlendProbes
                || directionalRenderer.lightProbeProxyVolumeOverride
                || directionalRenderer.lightmapIndex >= 0 && directionalRenderer.lightmapIndex != UnassignedLightmapIndexUnsigned
                || directionalRenderer.realtimeLightmapIndex >= 0 && directionalRenderer.realtimeLightmapIndex != UnassignedLightmapIndexUnsigned
                || camera && (!camera.isActiveAndEnabled || (camera.cullingMask & (1 << directionalRenderer.gameObject.layer)) == 0))
                throw new NotSupportedException("Directional additive requires its exact unchanged original static Material slot, no property block/lightmap and Off/classic BlendProbes without a proxy-volume override.");
            var original = contract.NativeMaterialColorCopy?.Original;
            foreach (var buffer in contract.Buffers)
            {
                if (buffer.Name == "UnityPerMaterial") continue;
                if (!source.GetConstantBuffer(buffer.Name).Equals(default(GraphicsBufferHandle))
                    || original && !original.GetConstantBuffer(buffer.Name).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Current additive inputs cannot replace an original Material constant-buffer override: " + buffer.Name + ".");
            }
        }
        private void SelectDirectionalLights(UniversalLightData data, List<int> selected)
        {
            selected.Clear();
            if (data == null || data.mainLightIndex < -1 || data.mainLightIndex >= data.visibleLights.Length
                || data.additionalLightsCount < 0 || data.additionalLightsCount > UniversalRenderPipeline.maxVisibleAdditionalLights)
                throw new NotSupportedException("Directional additive has no bounded exact current UniversalLightData additional-light set.");
            int nonMain = data.visibleLights.Length - (data.mainLightIndex >= 0 ? 1 : 0);
            if (data.additionalLightsCount == 0)
            {
                if (data.supportsAdditionalLights && nonMain != 0)
                    throw new NotSupportedException("Current additional-light count omits visible non-main lights; a source-compatible selected set is unavailable.");
                return;
            }
            if (!data.supportsAdditionalLights || data.shadeAdditionalLightsPerVertex || data.supportsLightLayers
                || data.additionalLightsCount != nonMain || data.maxPerObjectAdditionalLightsCount < nonMain)
                throw new NotSupportedException("Directional additive requires the complete current per-pixel additional set without budget truncation, vertex-light scheduling or an unqualified light-layer provider.");
            int layerMask = 1 << directionalRenderer.gameObject.layer;
            for (int index = 0; index < data.visibleLights.Length; index++)
            {
                if (index == data.mainLightIndex) continue;
                var visible = data.visibleLights[index]; var light = visible.light;
                if (!light) throw new NotSupportedException("A current additional light has no live exact Light owner; no affected-light omission is allowed.");
                if ((light.cullingMask & layerMask) == 0) continue;
                if (!light.isActiveAndEnabled || visible.lightType != LightType.Directional || light.type != LightType.Directional
                    || light.cookie || light.shadows != LightShadows.None || light.bakingOutput.lightmapBakeType != LightmapBakeType.Realtime)
                    throw new NotSupportedException("Affected additional Light '" + light.name + "' (" + light.GetInstanceID()
                        + ") requires its distinct punctual/cookie/shadow/baked producer; the directional route cannot skip it.");
                selected.Add(index);
            }
        }
        internal void RecordDirectionalAdditive(UniversalLightData data, UniversalCameraData camera, Renderer renderer, int slot)
        {
            if (!HasDirectionalAdditive) return;
            ValidateDirectionalRenderer(renderer, slot, camera?.camera);
            if (camera == null || !camera.camera) throw new NotSupportedException("Directional additive recording requires its current live camera.");
            SelectDirectionalLights(data, directionalIndices); directionalLights.Clear();
            directionalLightData = data; directionalCamera = camera.camera; directionalFrame = Time.frameCount; directionalUploadFrame = -1;
            directionalMain = data.mainLightIndex; directionalAdditionalCount = data.additionalLightsCount;
            directionalMaxPerObject = data.maxPerObjectAdditionalLightsCount; directionalSupportsAdditional = data.supportsAdditionalLights;
            directionalPerVertex = data.shadeAdditionalLightsPerVertex; directionalLightLayers = data.supportsLightLayers;
            foreach (int index in directionalIndices)
            {
                var visible = data.visibleLights[index]; var light = visible.light;
                UniversalRenderPipeline.InitializeLightConstants_Common(data.visibleLights, index, out var position, out var color, out _, out _, out _);
                if (!Finite(position) || !Finite(color) || position.w != 0)
                    throw new NotSupportedException("The actual current directional Light producer returned invalid constants.");
                directionalLights.Add(new DirectionalLightSnapshot { Owner = light, Index = index, CullingMask = light.cullingMask,
                    RenderingLayers = light.renderingLayerMask, OwnerTransform = light.transform.localToWorldMatrix,
                    VisibleTransform = visible.localToWorldMatrix, OwnerColor = light.color, FinalColor = visible.finalColor,
                    Intensity = light.intensity, Temperature = light.colorTemperature, UseTemperature = light.useColorTemperature,
                    Baking = light.bakingOutput, Color = color, Position = position });
            }
            directionalRecordings++;
        }
        private static bool SameDirectionalSelection(List<int> recorded, List<int> current)
        {
            if (recorded.Count != current.Count) return false;
            for (int index = 0; index < recorded.Count; index++)
                if (recorded[index] != current[index]) return false;
            return true;
        }
        private void ValidateDirectionalFrame(Renderer renderer, int slot, Camera camera, bool uploaded)
        {
            if (!HasDirectionalAdditive) return;
            ValidateDirectionalRenderer(renderer, slot, camera);
            var data = directionalLightData;
            if (!directionalCamera || camera != directionalCamera || directionalFrame != Time.frameCount || data == null
                || data.mainLightIndex != directionalMain || data.additionalLightsCount != directionalAdditionalCount
                || data.maxPerObjectAdditionalLightsCount != directionalMaxPerObject || data.supportsAdditionalLights != directionalSupportsAdditional
                || data.shadeAdditionalLightsPerVertex != directionalPerVertex || data.supportsLightLayers != directionalLightLayers
                || uploaded && directionalUploadFrame != Time.frameCount)
                throw new NotSupportedException("Directional additive camera/frame/pipeline light selection changed after recording or has no current upload.");
            SelectDirectionalLights(data, directionalScratch);
            if (!SameDirectionalSelection(directionalIndices, directionalScratch))
                throw new NotSupportedException("The exact affected additional directional Light set changed before submission.");
            foreach (var light in directionalLights) light.Validate(data);
            if (uploaded) directionalSubmissionValidations++;
        }
        private void ConfigureDirectionalAdditiveKeywords()
        {
            if (!HasDirectionalAdditive) return;
            foreach (string name in AdditionalLightKeywords)
            {
                var key = Copy.shader.keywordSpace.FindKeyword(name);
                if (!key.isValid) { if (name == "DIRECTIONAL") throw new NotSupportedException("Owned additive Shader lost its exact directional selector."); continue; }
                Copy.SetKeyword(in key, name == "DIRECTIONAL");
            }
        }
        private void ValidateDirectionalAdditiveKeywords()
        {
            if (!HasDirectionalAdditive) return;
            bool valid = Copy && Copy.IsKeywordEnabled("DIRECTIONAL");
            for (int i = 1; valid && i < AdditionalLightKeywords.Length; i++)
                valid = !Copy.IsKeywordEnabled(AdditionalLightKeywords[i]);
            if (!valid)
                throw new NotSupportedException("Owned additive submission lost its exact independently replayed directional target selection.");
        }
        private bool TryDirectionalValue(string name, PreviewMonoShaderContract.Field field, out Vector4 value)
        {
            var proof = contract.SourceControlGeometry?.DirectionalAdditive;
            if (proof != null && proof.SuppliesDisabledVolume(name, field.Name, field.Offset, field.Components, field.Rows, field.ArraySize, field.Type))
            { ValidateDirectionalRenderer(directionalRenderer, directionalSlot, null); value = Vector4.zero; return true; }
            if (proof != null && proof.SuppliesUnoccludedSelector(name, field.Name, field.Offset, field.Components, field.Rows, field.ArraySize, field.Type))
            { value = new Vector4(1, 0, 0, 0); return true; }
            value = default; return false;
        }
        // Buffer membership and order are fixed after preparation. Only their live words change.
        private void PrepareDirectionalTemplates()
        {
            if (!HasDirectionalAdditive) return;
            var templates = new List<Buffer>();
            foreach (var buffer in buffers)
                foreach (var field in buffer.Contract.Fields)
                {
                    if (field.Name != "_LightColor0" && field.Name != "_WorldSpaceLightPos0"
                        && !(buffer.Contract.Name == "UnityLighting" && contract.SourceControlDirectionalField(buffer.Contract.Name, field)))
                        continue;
                    foreach (var previous in templates)
                        if (ReferenceEquals(previous.Contract, buffer.Contract))
                            throw new InvalidOperationException("The directional light bank must have a single source contract.");
                    templates.Add(buffer);
                    break;
                }
            directionalTemplates = templates.ToArray();
        }
        private void UploadDirectionalAdditive(CommandBuffer command, Renderer renderer, int slot, Camera camera)
        {
            if (!HasDirectionalAdditive) return;
            ValidateDirectionalFrame(renderer, slot, camera, false);
            if (currentDepthProperties != null) throw new NotSupportedException("Directional additive cannot compose an unrelated submission property-block provider.");
            while (directionalBanks.Count < directionalLights.Count)
            {
                var owned = new DirectionalBankSlot(); directionalBanks.Add(owned);
                foreach (var template in directionalTemplates)
                {
                    var bank = new Buffer { Contract = template.Contract, Words = new Vector4[template.Words.Length] };
                    owned.Banks.Add(bank); bank.Gpu = new GraphicsBuffer(GraphicsBuffer.Target.Constant, bank.Words.Length, 16);
                    owned.Properties.SetConstantBuffer(Shader.PropertyToID(bank.Contract.Name), bank.Gpu, 0, bank.Contract.Bytes);
                }
            }
            for (int at = 0; at < directionalLights.Count; at++)
            {
                var owned = directionalBanks[at]; var light = directionalLights[at];
                for (int index = 0; index < owned.Banks.Count; index++)
                {
                    var bank = owned.Banks[index];
                    var template = directionalTemplates[index];
                    Array.Copy(template.Words, bank.Words, bank.Words.Length);
                    foreach (var field in bank.Contract.Fields)
                        if (field.Name == "_LightColor0" || field.Name == "_WorldSpaceLightPos0")
                        {
                            if (field.Type != 0 || field.Components != 4 || field.Rows != 0 || field.Count != 1 || field.Offset % 16 != 0)
                                throw new NotSupportedException("Directional additive Light fields must retain aligned exact Float32x4 source addresses.");
                            bank.Words[field.Offset / 16] = field.Name == "_LightColor0" ? light.Color : light.Position;
                        }
                    command.SetBufferData(bank.Gpu, bank.Words);
                }
                owned.UploadFrame = Time.frameCount; owned.Uploads++;
            }
            directionalUploadFrame = Time.frameCount; directionalUploads++;
        }
        internal MaterialPropertyBlock DirectionalAdditiveProperties(int index)
        {
            if (!HasDirectionalAdditive || index < 0 || index >= directionalLights.Count || directionalUploadFrame != Time.frameCount)
                throw new NotSupportedException("Directional additive has no exact current owned light bank for this submission.");
            var owned = directionalBanks[index]; directionalLights[index].Validate(directionalLightData);
            bool valid = owned.UploadFrame == Time.frameCount;
            foreach (var bank in owned.Banks)
                if (!valid || bank.Gpu == null || !bank.Gpu.IsValid() || !owned.Properties.HasConstantBuffer(Shader.PropertyToID(bank.Contract.Name)))
                { valid = false; break; }
            if (!valid)
                throw new NotSupportedException("Directional additive lost its current owned per-light constant-buffer association.");
            owned.Submissions++; directionalDraws++; return owned.Properties;
        }
        private void ReleaseDirectionalAdditive()
        {
            foreach (var owned in directionalBanks) { owned.Properties.Clear(); foreach (var bank in owned.Banks) bank.Gpu?.Dispose(); }
            directionalBanks.Clear(); directionalMaterials.Clear(); directionalLights.Clear(); directionalIndices.Clear(); directionalScratch.Clear();
            directionalTemplates = null; directionalRenderer = null; directionalCamera = null; directionalLightData = null;
        }
        private object DirectionalAdditiveDiagnostics() => !HasDirectionalAdditive ? null : new Dictionary<string, object>
        {
            ["PassIndex"] = contract.PassIndex, ["RendererId"] = directionalRenderer ? directionalRenderer.GetInstanceID() : 0,
            ["MaterialId"] = source ? source.GetInstanceID() : 0, ["MaterialSlot"] = directionalSlot,
            ["CameraId"] = directionalCamera ? directionalCamera.GetInstanceID() : 0, ["Frame"] = directionalFrame,
            ["MainLightIndex"] = directionalMain, ["CurrentAdditionalLightCount"] = directionalAdditionalCount,
            ["SelectedLightCount"] = directionalLights.Count, ["RecordCount"] = directionalRecordings,
            ["UploadCount"] = directionalUploads, ["SubmissionValidationCount"] = directionalSubmissionValidations, ["DrawCount"] = directionalDraws,
            ["Lights"] = directionalLights.Select((light, index) => new { LightId = light.Owner ? light.Owner.GetInstanceID() : 0, light.Index,
                light.CullingMask, light.RenderingLayers, Color = new[] { light.Color.x, light.Color.y, light.Color.z, light.Color.w },
                Position = new[] { light.Position.x, light.Position.y, light.Position.z, light.Position.w },
                Banks = index >= directionalBanks.Count ? null : directionalBanks[index].Banks.Select(bank => new {
                    bank.Contract.Name, bank.Contract.Bytes, ManagedBufferIdentity = bank.Gpu?.GetHashCode(),
                    UploadFrame = directionalBanks[index].UploadFrame, Uploads = directionalBanks[index].Uploads, Submissions = directionalBanks[index].Submissions }).ToArray() }).ToArray(),
            ["NativeBufferWordsVerified"] = false, ["PhysicalGpuDeliveryVerified"] = false,
            ["Policy"] = "Actual current additional realtime directional Lights, no cookie/shadow/LPPV. A replayed sole consumer maps unoccluded factor1 to canonical selector(1,0,0,0). Zero current additional set submits zero additive draws. Per-light owned banks are CPU association evidence, not native-word proof."
        };
    }
}
