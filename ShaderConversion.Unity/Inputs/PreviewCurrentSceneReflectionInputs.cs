using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewCurrentSceneReflectionProfile CurrentSceneReflection;

        private bool HasCurrentSceneReflectionTextureShape => Textures.Length == 1
            && Textures[0].Name == PreviewCurrentSceneReflectionProfile.CubeName && Textures[0].Dimension == 4
            && !Buffers.SelectMany(buffer => buffer.Fields).Any(parameter => parameter.Name.StartsWith("unity_SpecCube", StringComparison.Ordinal));

        private void ReadCurrentSceneReflectionInputs(byte[] bytes)
        {
            if (!HasCurrentSceneReflectionTextureShape) return;
            var owners = WithSharedViewport0Tree(bytes, Report, this, ReadCurrentSceneReflectionOwners);
            if (owners == null) return;
            Require(owners.Length != 0 && SharedViewport0?.ReflectionCubePropertySha256 != null,
                "Current-scene reflection requires its authenticated hidden Cube property and stored owners without overrides; no diagnostic replacement is supplied.");
            CurrentSceneReflection = new PreviewCurrentSceneReflectionProfile(SharedViewport0, Textures[0], owners);
        }

        internal long[] ReadCurrentSceneReflectionOwners(AssetTypeValueField tree, AssetsFileInstance assets, AssetsManager manager)
        {
            // This source shape consumes the Cube directly. HDR/box/blend words and
            // another resource require their own complete producer association.
            if (!HasCurrentSceneReflectionTextureShape) return null;
            Require(CanUseSharedViewport0(this), "Current-scene reflection requires its complete shared-viewport source contract.");
            var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
            if (properties.ContainsKey(PreviewCurrentSceneReflectionProfile.CubeName)) return null;
            Require(HasNoNonModifiableTextures(tree), "Current-scene reflection cannot replace an immutable authored texture.");
            var names = new HashSet<string>(Buffers.SelectMany(buffer => buffer.Fields)
                .Where(field => PreviewMonoBindings.IsCurrentInput(field.Name) && !properties.ContainsKey(field.Name))
                .Select(field => field.Name), StringComparer.Ordinal) { PreviewCurrentSceneReflectionProfile.CubeName };
            return assets.file.GetAssetsOfType(AssetClassID.Material)
                .Where(info => StoredMaterialOwners.Contains(info.PathId))
                .Where(info => HasStoredUnexposedInputAbsence(new[] { manager.GetBaseField(assets, info) }, names, out _))
                .Select(info => info.PathId).ToArray();
        }

        internal Material ValidateCurrentSceneReflectionOwner(Material material, Material copy)
        {
            ValidateSharedViewport0Owner(material, copy);
            var profile = CurrentSceneReflection;
            var owner = NativeMaterialOwner(material);
            if (profile == null || !profile.Matches(this) || !owner.HasValue || !profile.Owners.Contains(owner.Value))
                throw new NotSupportedException("Current-scene reflection requires its exact stored Material without authored Cube or current-input overrides.");
            var original = sharedViewport0Getter(owner.Value) as Material;
            if (!original || original.shader != SharedViewport0SourceShader)
                throw new NotSupportedException("Current-scene reflection lost its original member-owned Material.");
            return original;
        }
    }

    internal sealed class PreviewCurrentSceneReflectionProfile
    {
        internal const string CubeName = "unity_SpecCube0";
        private readonly PreviewSharedViewport0Receipt receipt;
        private readonly PreviewMonoShaderContract.TextureInput input;
        internal readonly long[] Owners;

        internal PreviewCurrentSceneReflectionProfile(PreviewSharedViewport0Receipt receipt,
            PreviewMonoShaderContract.TextureInput input, long[] owners)
        { this.receipt = receipt; this.input = input; Owners = owners; }

        internal bool Matches(PreviewMonoShaderContract contract)
            => receipt != null && ReferenceEquals(contract.SharedViewport0, receipt) && PreviewMonoShaderContract.CanUseSharedViewport0(contract)
                && receipt.ReflectionCubePropertySha256 != null
                && contract.Textures.Length == 1 && ReferenceEquals(contract.Textures[0], input)
                && input.Name == CubeName && input.Dimension == 4
                && !contract.Buffers.SelectMany(buffer => buffer.Fields).Any(field => field.Name.StartsWith("unity_SpecCube", StringComparison.Ordinal));

        internal bool Supplies(PreviewMonoShaderContract.TextureInput value) => ReferenceEquals(value, input);
    }

    // Borrowed current-scene resource, selected independently for each original static
    // renderer/slot. Metadata observations are CPU evidence, not native GPU-slot proof.
    internal sealed class PreviewCurrentSceneReflectionInputs
    {
        private sealed class CubeState
        {
            internal readonly int Width, Height, Mips, Anisotropy;
            internal readonly GraphicsFormat Format;
            internal readonly FilterMode Filter;
            internal readonly TextureWrapMode WrapU, WrapV, WrapW;
            internal readonly float MipBias;
            internal readonly uint UpdateCount;
            internal readonly bool Readable;

            internal CubeState(Cubemap cube)
            {
                Width = cube.width; Height = cube.height; Mips = cube.mipmapCount; Format = cube.graphicsFormat;
                Filter = cube.filterMode; WrapU = cube.wrapModeU; WrapV = cube.wrapModeV; WrapW = cube.wrapModeW;
                Anisotropy = cube.anisoLevel; MipBias = cube.mipMapBias; UpdateCount = cube.updateCount;
                Readable = cube.isReadable;
            }

            internal bool Matches(Cubemap cube)
                => Width == cube.width && Height == cube.height && Mips == cube.mipmapCount && Format == cube.graphicsFormat
                    && Filter == cube.filterMode && WrapU == cube.wrapModeU && WrapV == cube.wrapModeV && WrapW == cube.wrapModeW
                    && Anisotropy == cube.anisoLevel && MipBias.Equals(cube.mipMapBias) && UpdateCount == cube.updateCount
                    && Readable == cube.isReadable;

            internal object Diagnostics() => new { Width, Height, Mips, Format = Format.ToString(), Filter = Filter.ToString(),
                WrapU = WrapU.ToString(), WrapV = WrapV.ToString(), WrapW = WrapW.ToString(), Anisotropy, MipBias,
                UpdateCount, Readable };
        }

        private readonly PreviewMonoShaderContract contract;
        private readonly PreviewCurrentSceneReflectionProfile profile;
        private readonly MeshRenderer renderer;
        private readonly Material source;
        private readonly int slot;
        private readonly ReflectionProbeUsage usage;
        private readonly Transform anchor;
        private readonly List<Material> materials = new List<Material>();
        private readonly List<ReflectionProbeBlendInfo> probes = new List<ReflectionProbeBlendInfo>();
        private readonly HashSet<UnityEngine.Object> borrowed = new HashSet<UnityEngine.Object>();
        private readonly MaterialPropertyBlock slotProperties = new MaterialPropertyBlock(), rendererProperties = new MaterialPropertyBlock();
        private Cubemap cube;
        private ReflectionProbe probe;
        private ReflectionProbeMode probeMode;
        private float probeWeight;
        private CubeState state;
        private Material copy;
        private Camera camera;
        private Bounds bounds;
        private Vector3 anchorPosition;
        private int frame = -1, uploads, validations, validationFrame = -1;
        private object observedDefaultTexture, observedSelectedTexture;
        private object[] observedProbes;
        private string selection = "NotObserved";
        private bool retired;

        internal PreviewCurrentSceneReflectionInputs(PreviewMonoShaderContract contract, Material source, MeshRenderer renderer, int slot)
        {
            this.contract = contract; profile = contract.CurrentSceneReflection; this.source = source; this.renderer = renderer; this.slot = slot;
            if (!renderer || slot < 0) throw new NotSupportedException("Current-scene reflection requires a separate owned static renderer/Material slot.");
            usage = renderer.reflectionProbeUsage; anchor = renderer.probeAnchor;
            ValidateOwner(renderer, slot, null);
        }

        internal bool Supplies(PreviewMonoShaderContract.TextureInput input) => profile.Supplies(input);

        private Material ValidateOwner(Renderer actual, int materialSlot, Material ownedCopy)
        {
            if (retired) throw new ObjectDisposedException(nameof(PreviewCurrentSceneReflectionInputs));
            if (!renderer || actual != renderer || materialSlot != slot || !renderer.enabled || !renderer.gameObject.activeInHierarchy
                || renderer.reflectionProbeUsage != usage || renderer.probeAnchor != anchor || !source || source.enableInstancing)
                throw new NotSupportedException("Current-scene reflection renderer, slot, original probe settings or Material changed.");
            materials.Clear(); renderer.GetSharedMaterials(materials);
            if (slot >= materials.Count || materials[slot] != source)
                throw new NotSupportedException("Current-scene reflection lost its original Material slot.");
            var original = contract.ValidateCurrentSceneReflectionOwner(source, ownedCopy);
            // Do not merge block scopes or replace any effective authored override.
            renderer.GetPropertyBlock(slotProperties, slot);
            var block = slotProperties;
            if (slotProperties.isEmpty)
            {
                // An absent and an explicit-empty slot read back alike. Reject a
                // consumed whole-renderer override rather than guessing precedence.
                renderer.GetPropertyBlock(rendererProperties); block = rendererProperties;
            }
            if (block.HasProperty(PreviewCurrentSceneReflectionProfile.CubeName))
                throw new NotSupportedException("An effective reflection property-block override requires its own resource route; the original block is preserved.");
            return original;
        }

        private enum SelectionKind { OffDefault, EmptyDefault, SoleWeightOneProbe }

        private static SelectionKind ReadSelectionPolicy(ReflectionProbeUsage usage, int count, bool live, float weight, ReflectionProbeMode mode)
        {
            if (usage == ReflectionProbeUsage.Off) return SelectionKind.OffDefault;
            if (usage == ReflectionProbeUsage.BlendProbes && count == 0) return SelectionKind.EmptyDefault;
            if (usage == ReflectionProbeUsage.BlendProbes && count == 1 && live && weight == 1f
                && (mode == ReflectionProbeMode.Baked || mode == ReflectionProbeMode.Custom)) return SelectionKind.SoleWeightOneProbe;
            throw new NotSupportedException("Current-scene reflection requires Off, an empty BlendProbes list, or exactly one live enabled Baked/Custom probe with weight1. Other selection/blending/scheduling remains unqualified.");
        }

        private static object ObserveTexture(Texture texture) => texture ? new {
            InstanceId = texture.GetInstanceID(), Name = texture.name, Type = texture.GetType().FullName,
            Dimension = texture.dimension.ToString(), Width = texture.width, Height = texture.height,
            Format = texture.graphicsFormat.ToString(), Mips = texture.mipmapCount, UpdateCount = texture.updateCount } : null;

        private void ObserveProbes()
        {
            observedProbes = probes.Select(value => {
                var current = value.probe;
                return (object)new { Weight = value.weight, ProbeId = current ? current.GetInstanceID() : 0,
                    Name = current ? current.name : null, Live = current != null,
                    Enabled = current && current.enabled, Active = current && current.gameObject.activeInHierarchy,
                    Mode = current ? current.mode.ToString() : null, Texture = current ? ObserveTexture(current.texture) : null };
            }).ToArray();
        }

        private Cubemap SelectCurrent(out ReflectionProbe selectedProbe, out ReflectionProbeMode selectedMode, out float selectedWeight)
        {
            selection = "Unqualified"; probes.Clear();
            if (usage == ReflectionProbeUsage.BlendProbes) renderer.GetClosestReflectionProbes(probes);
            var influence = probes.Count == 1 ? probes[0] : default;
            selectedProbe = influence.probe; selectedWeight = influence.weight;
            selectedMode = selectedProbe ? selectedProbe.mode : default;
            SelectionKind kind;
            try { kind = ReadSelectionPolicy(usage, probes.Count, selectedProbe && selectedProbe.isActiveAndEnabled, selectedWeight, selectedMode); }
            catch (NotSupportedException) { observedDefaultTexture = null; observedSelectedTexture = null; ObserveProbes(); throw; }
            selection = kind.ToString();
            var resource = kind == SelectionKind.SoleWeightOneProbe ? selectedProbe.texture : ReflectionProbe.defaultTexture;
            observedSelectedTexture = ObserveTexture(resource);
            observedDefaultTexture = kind == SelectionKind.SoleWeightOneProbe ? null : observedSelectedTexture;
            var value = resource as Cubemap;
            if (!value || value.dimension != TextureDimension.Cube || value.width <= 0 || value.height != value.width
                || value.mipmapCount <= 0 || value.streamingMipmaps)
            {
                ObserveProbes();
                throw new NotSupportedException("Current-scene reflection needs an existing ready non-streaming Cubemap. RenderTexture/realtime or streaming resource scheduling remains unqualified.");
            }
            if (observedProbes == null || probe != selectedProbe || probeMode != selectedMode || probeWeight != selectedWeight || cube != value) ObserveProbes();
            return value;
        }

        private void ValidateMaterialTexture(Material material, Cubemap selected)
        {
            // Stored unexposed assignments and effective MPBs were checked separately.
            // Unity cannot read a texture absent from this original Shader's properties.
            if (!material.HasProperty(PreviewCurrentSceneReflectionProfile.CubeName)) return;
            var authored = material.GetTexture(PreviewCurrentSceneReflectionProfile.CubeName);
            if (authored && authored != selected)
                throw new NotSupportedException("A current Material reflection texture override differs from the selected scene Cube; it is not replaced.");
        }

        internal void Upload(Renderer actual, int materialSlot, Camera currentCamera, Material ownedCopy)
        {
            frame = -1;
            var original = ValidateOwner(actual, materialSlot, ownedCopy);
            if (!currentCamera || !currentCamera.isActiveAndEnabled || (currentCamera.cullingMask & (1 << renderer.gameObject.layer)) == 0)
                throw new NotSupportedException("Current-scene reflection requires the owning draw's live camera.");
            var selected = SelectCurrent(out var selectedProbe, out var selectedMode, out var selectedWeight);
            ValidateMaterialTexture(source, selected); ValidateMaterialTexture(original, selected);
            probe = selectedProbe; probeMode = selectedMode; probeWeight = selectedWeight;
            borrowed.Add(selected); if (probe) borrowed.Add(probe);
            cube = selected; state = new CubeState(selected); copy = ownedCopy; camera = currentCamera;
            bounds = renderer.bounds; anchorPosition = anchor ? anchor.position : default;
            ownedCopy.SetTexture(PreviewCurrentSceneReflectionProfile.CubeName, selected);
            if (ownedCopy.GetTexture(PreviewCurrentSceneReflectionProfile.CubeName) != selected)
                throw new NotSupportedException("The owned reflection Material did not retain the selected current-scene Cube.");
            frame = Time.frameCount; uploads++;
        }

        internal void ValidateDelivery(Renderer actual, int materialSlot, Camera currentCamera)
        {
            var original = ValidateOwner(actual, materialSlot, copy);
            var selected = SelectCurrent(out var selectedProbe, out var selectedMode, out var selectedWeight);
            if (frame != Time.frameCount || !camera || currentCamera != camera || !camera.isActiveAndEnabled
                || (camera.cullingMask & (1 << renderer.gameObject.layer)) == 0 || !cube || selected != cube
                || (!ReferenceEquals(probe, null) && !probe) || selectedProbe != probe || selectedMode != probeMode || selectedWeight != probeWeight
                || !renderer.bounds.Equals(bounds) || anchor && !anchor.position.Equals(anchorPosition)
                || state == null || !state.Matches(cube) || !copy || copy.GetTexture(PreviewCurrentSceneReflectionProfile.CubeName) != cube)
            {
                ObserveProbes(); observedSelectedTexture = ObserveTexture(selected);
                throw new NotSupportedException("Current-scene reflection probe/texture/weight selection, resource observations or draw lifetime changed after upload.");
            }
            ValidateMaterialTexture(source, cube); ValidateMaterialTexture(original, cube);
            validationFrame = Time.frameCount; validations++;
        }

        internal void Retire() { retired = true; frame = -1; }
        internal void Release()
        {
            cube = null; probe = null; state = null; copy = null; camera = null; materials.Clear(); probes.Clear(); borrowed.Clear();
            observedDefaultTexture = null; observedSelectedTexture = null; observedProbes = null;
            slotProperties.Clear(); rendererProperties.Clear();
        }
        internal object Diagnostics() => new { RendererId = renderer ? renderer.GetInstanceID() : 0, MaterialSlot = slot,
            SourceMaterialId = source ? source.GetInstanceID() : 0, CameraId = camera ? camera.GetInstanceID() : 0,
            Frame = frame, UploadCount = uploads, SubmissionValidationCount = validations,
            RegistrationOwnerValidated = true, UploadValidatedForFrame = frame >= 0,
            SubmissionValidatedForFrame = frame >= 0 && validationFrame == frame, LastSubmissionValidationFrame = validationFrame,
            ReflectionProbeUsage = usage.ToString(), ProbeAnchorId = anchor ? anchor.GetInstanceID() : 0,
            SelectionMode = selection, ClosestProbeCount = usage == ReflectionProbeUsage.BlendProbes ? (int?)probes.Count : null,
            SelectedProbeId = probe ? probe.GetInstanceID() : 0, SelectedProbeMode = probe ? probeMode.ToString() : null,
            SelectedProbeWeight = probe ? (float?)probeWeight : null, ClosestProbesObserved = observedProbes,
            SelectedTextureObserved = observedSelectedTexture, BorrowedObjectReferences = borrowed.Count,
            DefaultTextureObserved = observedDefaultTexture, DefaultCubeId = !probe && cube ? cube.GetInstanceID() : 0,
            SelectedCubeId = cube ? cube.GetInstanceID() : 0, ResourceObservations = state?.Diagnostics(),
            Policy = "Borrowed current default Cube or sole live enabled weight1 Baked/Custom probe texture; no first-probe choice, blending, generated pixels, HDR words or native GPU-slot/content proof. CPU resource observations detect observable changes at submission; they do not establish immutability." };
    }
}
